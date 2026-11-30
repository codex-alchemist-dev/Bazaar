using Bazaar.Server.Support.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.Support;

/// <summary>
/// The ticket service (doc 77 section 9). Rules in one place:
/// users file problems, questions and feedback (and the other categories) and see only their own tickets and the public messages on
/// them; staff (<c>support.staff</c>) see everything, take unassigned tickets, write internal notes and change status; taking a
/// colleague's ticket needs <c>support.reassign</c>; agents file only the configured categories (default AccessRequest and
/// PlatformProblem), within a quota, a cooldown and a duplicate check, and can close but never resolve their own tickets; a denied
/// conversation read throws. Every write appends an audit entry first and is refused if the append fails.
/// </summary>
public sealed class TicketService(
    ITicketStore store,
    SupportAudit audit,
    ISupportCapabilityChecker caps,
    ISupportOptionsProvider options,
    SupportCounters counters,
    TimeProvider clock,
    IEnumerable<ITicketLinkResolver> resolvers,
    IEnumerable<ISupportEventSink> sinks) : ITicketService
{
    public const int SubjectMaxChars = 200;
    public const int LinkRefMaxChars = 256;
    public const int ListMaxLimit = 200;

    /// <summary>The principal that performs the auto-close sweep and nothing else.</summary>
    public static readonly Principal AutoClosePrincipal = Principal.System("support-autoclose");

    private readonly SupportAccess _access = new(caps);

    public async ValueTask<TicketResult> CreateAsync(NewTicket request, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        var settings = options.Current;
        if (actor.Kind is not (PrincipalKind.User or PrincipalKind.Agent))
        {
            return Denied(TicketError.Forbidden, SupportCounters.DeniedByRole);
        }

        if (!Enum.IsDefined(request.Category) || !ValidSubject(request.Subject) || !ValidBody(request.Body, settings) || !ValidLinks(request.Links))
        {
            return TicketResult.Fail(TicketError.InvalidInput);
        }

        var agent = actor.Kind == PrincipalKind.Agent;
        var now = clock.GetUtcNow();
        var subject = request.Subject.Trim();
        if (agent)
        {
            var refusal = await CheckAgentFilingAsync(request.Category, subject, actor, settings, now, ct).ConfigureAwait(false);
            if (refusal is not null)
            {
                return refusal;
            }
        }
        else
        {
            var role = await _access.RoleOfAsync(actor, ct).ConfigureAwait(false);
            if (!role.CanFile)
            {
                return Denied(TicketError.Forbidden, SupportCounters.DeniedByRole);
            }

            var open = await store.ListAsync(new TicketFilter(actor, TicketLifecycle.CountsTowardQuota, Limit: 0), ct).ConfigureAwait(false);
            if (open.Total >= settings.UserMaxOpen)
            {
                return TicketResult.Fail(TicketError.QuotaExceeded);
            }
        }

        var id = TicketId.New();
        var ticket = new Ticket(id, actor, request.Category, subject, TicketStatus.Open, null, now, now, agent);
        var first = new TicketMessage(id, 1, actor, MessageVisibility.Public, request.Body, 1, now);
        var links = (request.Links ?? []).Select(l => new TicketLink(id, l.Kind, l.Ref.Trim(), actor, now)).ToList();

        await audit.AppendAsync(
            SupportAuditKinds.TicketCreate, actor,
            new Dictionary<string, string> { ["ticket"] = id.Value, ["category"] = request.Category.ToString(), ["agent_origin"] = agent ? "true" : "false" }, ct)
            .ConfigureAwait(false);
        if (agent)
        {
            await audit.AppendAsync(SupportAuditKinds.AgentFile, actor, new Dictionary<string, string> { ["ticket"] = id.Value, ["category"] = request.Category.ToString() }, ct)
                .ConfigureAwait(false);
        }

        if (!await store.TryCreateAsync(ticket, first, links, ct).ConfigureAwait(false))
        {
            return TicketResult.Fail(TicketError.Conflict);
        }

        counters.Increment(SupportCounters.Created);
        await EmitAsync(SupportEventKind.Opened, ticket, actor, ct).ConfigureAwait(false);
        return TicketResult.Ok(ticket);
    }

    public async ValueTask<TicketResult> GetAsync(TicketId id, Principal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var (ticket, _) = await LoadVisibleAsync(id, viewer, ct).ConfigureAwait(false);
        return ticket is null ? TicketResult.Fail(TicketError.NotFound) : TicketResult.Ok(ticket);
    }

    public async ValueTask<MessageResult> PostAsync(TicketId id, NewMessage message, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(actor);
        var (ticket, role) = await LoadVisibleAsync(id, actor, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            return MessageResult.Fail(TicketError.NotFound);
        }

        if (!Enum.IsDefined(message.Visibility) || !ValidBody(message.Body, options.Current))
        {
            return MessageResult.Fail(TicketError.InvalidInput);
        }

        var requester = ticket.CreatedBy.Equals(actor);
        if (!role.IsStaff && !requester)
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return MessageResult.Fail(TicketError.Forbidden);
        }

        if (message.Visibility == MessageVisibility.Internal && !role.IsStaff)
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return MessageResult.Fail(TicketError.Forbidden);
        }

        if (ticket.Status == TicketStatus.Closed)
        {
            return MessageResult.Fail(TicketError.Closed);
        }

        var now = clock.GetUtcNow();
        var reopen = ticket.Status == TicketStatus.Resolved && requester && !role.IsStaff && message.Visibility == MessageVisibility.Public;
        var next = ticket with { UpdatedAt = now, Status = reopen ? TicketStatus.InProgress : ticket.Status, ResolvedAt = reopen ? null : ticket.ResolvedAt };

        await audit.AppendAsync(
            SupportAuditKinds.Message, actor,
            new Dictionary<string, string> { ["ticket"] = id.Value, ["visibility"] = message.Visibility.ToString(), ["reopened"] = reopen ? "true" : "false" }, ct)
            .ConfigureAwait(false);
        if (!await store.TryReplaceAsync(ticket, next, ct).ConfigureAwait(false))
        {
            return MessageResult.Fail(TicketError.Conflict);
        }

        var stored = await store.AppendMessageAsync(new TicketMessage(id, 0, actor, message.Visibility, message.Body, 1, now), ct).ConfigureAwait(false);
        if (stored is null)
        {
            return MessageResult.Fail(TicketError.NotFound);
        }

        if (reopen)
        {
            counters.Increment(SupportCounters.Reopened);
            await EmitAsync(SupportEventKind.StatusChanged, next, actor, ct).ConfigureAwait(false);
        }

        await EmitAsync(SupportEventKind.Message, next, actor, ct).ConfigureAwait(false);
        return MessageResult.Ok(stored);
    }

    public async ValueTask<MessageResult> EditMessageAsync(TicketId id, long seq, string body, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(actor);
        var (ticket, role) = await LoadVisibleAsync(id, actor, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            return MessageResult.Fail(TicketError.NotFound);
        }

        if (!ValidBody(body, options.Current))
        {
            return MessageResult.Fail(TicketError.InvalidInput);
        }

        if (ticket.Status == TicketStatus.Closed)
        {
            return MessageResult.Fail(TicketError.Closed);
        }

        var all = await store.ListMessagesAsync(id, ct).ConfigureAwait(false);
        var latest = all.Where(m => m.Seq == seq).MaxBy(m => m.Revision);
        if (latest is null || (latest.Visibility == MessageVisibility.Internal && !role.IsStaff))
        {
            return MessageResult.Fail(TicketError.NotFound);
        }

        if (!latest.Author.Equals(actor))
        {
            counters.Increment(SupportCounters.DeniedByOwnership);
            return MessageResult.Fail(TicketError.Forbidden);
        }

        var now = clock.GetUtcNow();
        await audit.AppendAsync(
            SupportAuditKinds.Message, actor,
            new Dictionary<string, string> { ["ticket"] = id.Value, ["seq"] = seq.ToString(System.Globalization.CultureInfo.InvariantCulture), ["edit"] = "true" }, ct)
            .ConfigureAwait(false);
        if (!await store.TryReplaceAsync(ticket, ticket with { UpdatedAt = now }, ct).ConfigureAwait(false))
        {
            return MessageResult.Fail(TicketError.Conflict);
        }

        var stored = await store.AppendMessageAsync(latest with { Body = body, PostedAt = now }, ct).ConfigureAwait(false);
        return stored is null ? MessageResult.Fail(TicketError.NotFound) : MessageResult.Ok(stored);
    }

    public async ValueTask<TicketResult> ChangeStatusAsync(TicketId id, TicketStatus target, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (ticket, role) = await LoadVisibleAsync(id, actor, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            return TicketResult.Fail(TicketError.NotFound);
        }

        if (!Enum.IsDefined(target))
        {
            return TicketResult.Fail(TicketError.InvalidInput);
        }

        if (!TicketLifecycle.CanTransition(ticket.Status, target))
        {
            counters.Increment(SupportCounters.InvalidTransitions);
            return TicketResult.Fail(ticket.Status == TicketStatus.Closed ? TicketError.Closed : TicketError.InvalidTransition);
        }

        // The requester (a user or an agent) may withdraw the ticket (close) or send it back ("that did not fix it").
        // Resolving is staff work: an agent's, or a requester's, claim that it is resolved is never accepted.
        var requester = ticket.CreatedBy.Equals(actor);
        var requesterMove = requester && (target == TicketStatus.Closed || (ticket.Status == TicketStatus.Resolved && target == TicketStatus.InProgress));
        if (!role.IsStaff && !requesterMove)
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return TicketResult.Fail(TicketError.Forbidden);
        }

        var now = clock.GetUtcNow();
        var next = ticket with
        {
            Status = target,
            UpdatedAt = now,
            ResolvedAt = target == TicketStatus.Resolved ? now : target == TicketStatus.InProgress ? null : ticket.ResolvedAt,
        };
        await audit.AppendAsync(
            SupportAuditKinds.Status, actor,
            new Dictionary<string, string> { ["ticket"] = id.Value, ["from"] = ticket.Status.ToString(), ["to"] = target.ToString() }, ct)
            .ConfigureAwait(false);
        if (!await store.TryReplaceAsync(ticket, next, ct).ConfigureAwait(false))
        {
            return TicketResult.Fail(TicketError.Conflict);
        }

        var counter = target switch
        {
            TicketStatus.Resolved => SupportCounters.Resolved,
            TicketStatus.Closed => SupportCounters.Closed,
            TicketStatus.InProgress when ticket.Status == TicketStatus.Resolved => SupportCounters.Reopened,
            _ => null,
        };
        if (counter is not null)
        {
            counters.Increment(counter);
        }

        await EmitAsync(SupportEventKind.StatusChanged, next, actor, ct).ConfigureAwait(false);
        return TicketResult.Ok(next);
    }

    public async ValueTask<TicketResult> AssignAsync(TicketId id, Principal? assignee, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (ticket, role) = await LoadVisibleAsync(id, actor, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            return TicketResult.Fail(TicketError.NotFound);
        }

        if (!role.IsStaff)
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return TicketResult.Fail(TicketError.Forbidden);
        }

        if (ticket.Status == TicketStatus.Closed)
        {
            return TicketResult.Fail(TicketError.Closed);
        }

        var current = ticket.AssignedTo;
        if (Equals(current, assignee))
        {
            return TicketResult.Ok(ticket);
        }

        // A staff member may take an unassigned ticket or release one they hold. Everything else, including giving a ticket to a
        // colleague or taking one a colleague holds, is a reassignment.
        var selfService = (current is null && actor.Equals(assignee)) || (actor.Equals(current) && assignee is null);
        var reassign = !selfService;
        if (reassign && options.Current.ReassignRequiresOwner && !role.CanReassign)
        {
            counters.Increment(SupportCounters.DeniedByOwnership);
            return TicketResult.Fail(TicketError.Forbidden);
        }

        if (assignee is not null)
        {
            var assigneeRole = await _access.RoleOfAsync(assignee, ct).ConfigureAwait(false);
            if (!assigneeRole.IsStaff)
            {
                return TicketResult.Fail(TicketError.InvalidAssignee);
            }
        }

        var now = clock.GetUtcNow();
        var next = ticket with { AssignedTo = assignee, UpdatedAt = now };
        var kind = current is not null && assignee is not null ? SupportAuditKinds.Reassign : SupportAuditKinds.Assign;
        await audit.AppendAsync(
            kind, actor,
            new Dictionary<string, string>
            {
                ["ticket"] = id.Value,
                ["from"] = current?.ToString() ?? "none",
                ["to"] = assignee?.ToString() ?? "none",
            }, ct)
            .ConfigureAwait(false);
        if (!await store.TryReplaceAsync(ticket, next, ct).ConfigureAwait(false))
        {
            return TicketResult.Fail(TicketError.Conflict);
        }

        counters.Increment(kind == SupportAuditKinds.Reassign ? SupportCounters.Reassigned : SupportCounters.Assigned);
        await EmitAsync(kind == SupportAuditKinds.Reassign ? SupportEventKind.Reassigned : SupportEventKind.Assigned, next, actor, ct).ConfigureAwait(false);
        return TicketResult.Ok(next);
    }

    public async ValueTask<TicketResult> AddLinkAsync(TicketId id, TicketLinkKind kind, string reference, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(actor);
        var (ticket, role) = await LoadVisibleAsync(id, actor, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            return TicketResult.Fail(TicketError.NotFound);
        }

        if (!role.IsStaff)
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return TicketResult.Fail(TicketError.Forbidden);
        }

        if (!Enum.IsDefined(kind) || !ValidReference(reference))
        {
            return TicketResult.Fail(TicketError.InvalidInput);
        }

        if (ticket.Status == TicketStatus.Closed)
        {
            return TicketResult.Fail(TicketError.Closed);
        }

        var now = clock.GetUtcNow();
        var trimmed = reference.Trim();
        await audit.AppendAsync(
            SupportAuditKinds.Link, actor,
            new Dictionary<string, string> { ["ticket"] = id.Value, ["kind"] = kind.ToString(), ["ref_hash"] = SupportAudit.Hash(trimmed) }, ct)
            .ConfigureAwait(false);
        if (await store.AddLinkAsync(new TicketLink(id, kind, trimmed, actor, now), ct).ConfigureAwait(false))
        {
            await EmitAsync(SupportEventKind.LinkAdded, ticket, actor, ct).ConfigureAwait(false);
        }

        return TicketResult.Ok(ticket);
    }

    public async ValueTask<TicketPage> ListAsync(TicketQuery query, Principal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(viewer);
        if (viewer.Kind is not (PrincipalKind.User or PrincipalKind.Agent))
        {
            return new TicketPage([], 0);
        }

        var role = await _access.RoleOfAsync(viewer, ct).ConfigureAwait(false);
        var filter = new TicketFilter(
            CreatedBy: role.CanViewAll ? null : viewer,
            Statuses: query.Statuses,
            UnassignedOnly: query.UnassignedOnly,
            AssignedTo: query.AssignedTo,
            Offset: Math.Max(0, query.Offset),
            Limit: Math.Clamp(query.Limit, 0, ListMaxLimit));
        return await store.ListAsync(filter, ct).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<TicketMessage>> MessagesAsync(TicketId id, Principal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var (ticket, role) = await LoadVisibleAsync(id, viewer, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            await audit.AppendAsync(SupportAuditKinds.ReadDenied, viewer, new Dictionary<string, string> { ["ticket"] = id.Value }, ct).ConfigureAwait(false);
            throw new TicketAccessDeniedException();
        }

        var all = await store.ListMessagesAsync(id, ct).ConfigureAwait(false);
        return
        [
            .. all.GroupBy(m => m.Seq).Select(g => g.MaxBy(m => m.Revision)!)
                .Where(m => m.Visibility == MessageVisibility.Public || role.CanViewAll)
                .OrderBy(m => m.Seq),
        ];
    }

    public async ValueTask<IReadOnlyList<ResolvedTicketLink>> LinksAsync(TicketId id, Principal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var (ticket, role) = await LoadVisibleAsync(id, viewer, ct).ConfigureAwait(false);
        if (ticket is null)
        {
            await audit.AppendAsync(SupportAuditKinds.ReadDenied, viewer, new Dictionary<string, string> { ["ticket"] = id.Value }, ct).ConfigureAwait(false);
            throw new TicketAccessDeniedException();
        }

        // Links staff added may be internal (an alert, a crash report); the requester sees only the links they added themselves.
        var links = (await store.ListLinksAsync(id, ct).ConfigureAwait(false)).Where(l => role.CanViewAll || l.AddedBy.Equals(viewer));
        var result = new List<ResolvedTicketLink>();
        foreach (var link in links)
        {
            result.Add(await ResolveLinkAsync(link, viewer, ct).ConfigureAwait(false));
        }

        return result;
    }

    internal async ValueTask<(Ticket? Ticket, SupportRole Role)> LoadVisibleAsync(TicketId id, Principal who, CancellationToken ct)
    {
        var role = await _access.RoleOfAsync(who, ct).ConfigureAwait(false);
        if (who.Kind is not (PrincipalKind.User or PrincipalKind.Agent))
        {
            counters.Increment(SupportCounters.DeniedByRole);
            return (null, role);
        }

        var ticket = await store.GetAsync(id, ct).ConfigureAwait(false);
        if (ticket is null || !(role.CanViewAll || ticket.CreatedBy.Equals(who)))
        {
            // A ticket the viewer may not see looks exactly like one that does not exist.
            counters.Increment(SupportCounters.DeniedByOwnership);
            return (null, role);
        }

        return (ticket, role);
    }

    private async ValueTask<ResolvedTicketLink> ResolveLinkAsync(TicketLink link, Principal viewer, CancellationToken ct)
    {
        var resolver = resolvers.FirstOrDefault(r => r.Kind == link.Kind);
        if (resolver is null)
        {
            return new ResolvedTicketLink(link, link.Ref, null, false, false);
        }

        LinkResolution resolution;
        try
        {
            resolution = await resolver.ResolveAsync(link.Ref, viewer, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TimeoutException or IOException)
        {
            // A broken owning module shows the raw reference; it never fails the ticket view.
            return new ResolvedTicketLink(link, link.Ref, null, false, false);
        }

        if (!resolution.CanOpen)
        {
            var phrase = link.Kind is TicketLinkKind.Gc or TicketLinkKind.GcMessage ? "Linked to a private conversation" : "Linked to an item you cannot open";
            return new ResolvedTicketLink(link, phrase, null, false, true);
        }

        return new ResolvedTicketLink(link, resolution.Title, resolution.DeepLink, true, true);
    }

    private async ValueTask<TicketResult?> CheckAgentFilingAsync(
        TicketCategory category, string subject, Principal agent, SupportOptions settings, DateTimeOffset now, CancellationToken ct)
    {
        if (!settings.AgentFileEnabled)
        {
            return TicketResult.Fail(TicketError.Disabled);
        }

        if (!settings.AgentCategories.Contains(category))
        {
            return Denied(TicketError.CategoryNotAllowed, SupportCounters.DeniedByRole);
        }

        var open = await store.ListAsync(new TicketFilter(agent, TicketLifecycle.CountsTowardQuota, Limit: ListMaxLimit), ct).ConfigureAwait(false);
        var fingerprint = SubjectFingerprint.Of(subject);
        var duplicate = open.Items.FirstOrDefault(t => SubjectFingerprint.Of(t.Subject) == fingerprint);
        if (duplicate is not null)
        {
            return TicketResult.Fail(TicketError.Duplicate, duplicate.Id);
        }

        if (open.Total >= settings.AgentMaxOpen)
        {
            return TicketResult.Fail(TicketError.QuotaExceeded);
        }

        if (settings.AgentCooldownMinutes > 0)
        {
            var recent = await store.ListAsync(new TicketFilter(agent, CreatedAfter: now - TimeSpan.FromMinutes(settings.AgentCooldownMinutes), Limit: 1), ct).ConfigureAwait(false);
            if (recent.Total > 0)
            {
                return TicketResult.Fail(TicketError.Cooldown);
            }
        }

        return null;
    }

    private TicketResult Denied(TicketError error, string counter)
    {
        counters.Increment(counter);
        return TicketResult.Fail(error);
    }

    internal async ValueTask EmitAsync(SupportEventKind kind, Ticket ticket, Principal actor, CancellationToken ct)
    {
        var e = new SupportEvent(kind, ticket.Id, ticket.Subject, ticket.Status, actor, clock.GetUtcNow());
        _ = await store.AppendEventAsync(e, ct).ConfigureAwait(false);
        foreach (var sink in sinks)
        {
            try
            {
                await sink.OnEventAsync(e, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TimeoutException or IOException)
            {
                // Notification is best effort: a failing client stream or GC bridge never undoes a ticket change.
            }
        }
    }

    private static bool ValidSubject(string? subject) =>
        subject is not null && subject.Trim().Length is >= 1 and <= SubjectMaxChars && !subject.Any(char.IsControl);

    private static bool ValidBody(string? body, SupportOptions settings) =>
        !string.IsNullOrWhiteSpace(body) && body.Length <= settings.MessageMaxChars
        && !body.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));

    private static bool ValidReference(string reference) =>
        reference.Trim().Length is >= 1 and <= LinkRefMaxChars && !reference.Any(char.IsControl);

    private static bool ValidLinks(IReadOnlyList<NewTicketLink>? links) =>
        links is null || (links.Count <= 20 && links.All(l => Enum.IsDefined(l.Kind) && ValidReference(l.Ref)));
}
