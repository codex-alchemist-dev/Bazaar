using System.Text.RegularExpressions;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GitHub.Pr;

/// <summary>What <see cref="GitHubPrService.ApplyAsync"/> did for one event.</summary>
/// <param name="GcId">The PR's GC.</param>
/// <param name="GcCreated">True when this call created the GC.</param>
/// <param name="Applied">True when the event's PR state was written to the read model (false for an older event).</param>
public sealed record GitHubPrApplyResult(Guid GcId, bool GcCreated, bool Applied);

/// <summary>
/// PR GC creation and the PR read model (doc 21, work package 6 <c>PrService</c>). For an event about a PR it finds or creates the
/// PR GC once, keyed by the PR node id, and records <c>github_pr</c>: repo, number, title, state, draft, head and base, author login
/// and <c>gc_id</c>. The GC id is derived from the node id and <c>github_pr.pr_node_id</c> and <c>gc_id</c> are unique, so concurrent
/// callers and replays converge on one GC and one row. Only <c>pull_request</c> events change PR state, and an older one is never
/// applied over newer state (<see cref="GitHubEventOrdering"/>), decided under a row lock by the store. Members are the owner (by default, resolved from the database; doc 21 Owner membership), the bridge, and
/// the agents that authored, were assigned or were asked to review the PR (doc 21 Event mapping); agents named by a later event
/// are added then. The SQL lives in the store (<see cref="IGitHubPrRowStore"/>, implemented by the Postgres provider).
/// </summary>
public sealed partial class GitHubPrService(
    IGitHubPrRowStore store,
    IGitHubPrGcFactory factory,
    IGitHubGcDirectory directory,
    GitHubPrGcOptions options,
    Guid creator,
    Guid? bridge,
    ILogger<GitHubPrService> logger,
    IGitHubOwnerResolver? ownerResolver = null)
{
    private static readonly Regex _sha = ShaRegex();

    /// <summary>The GC id for a PR node id. Stable, so every caller derives the same one.</summary>
    public static Guid GcIdFor(string prNodeId) => DeterministicGuid("github:pr:" + prNodeId);

    // A SHA-256 prefix of the seed, the same construction as GcCreateService.DeterministicGcId, kept here so the module needs no GC internals.
    private static Guid DeterministicGuid(string seed) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed)).AsSpan(0, 16));

    /// <summary>Registers the PR on first sight and applies the event's state in order. Returns null when the event is not about a PR or cannot register one.</summary>
    public async Task<GitHubPrApplyResult?> ApplyAsync(GitHubEvent ev, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ev);
        if (string.IsNullOrEmpty(ev.PrNodeId))
            return null;
        var node = ev.PrNodeId;
        var gcId = GcIdFor(node);
        var created = false;
        IReadOnlyList<Guid> atCreate = [];
        Guid? owner = null;

        var known = await store.FindGcIdAsync(node, cancellationToken).ConfigureAwait(false);
        if (known is null)
        {
            if (ev.Number is not { } number)
            {
                LogNoNumber(logger, ev.EventId);
                return null;
            }

            owner = await OwnerMemberAsync(cancellationToken).ConfigureAwait(false);
            atCreate = await MembersAtCreateAsync(ev, owner, cancellationToken).ConfigureAwait(false);
            created = await factory.EnsureAsync(
                gcId, TitleFor(ev, number), creator, atCreate,
                new Dictionary<string, string> { ["provider"] = "github", ["pr_node_id"] = node, ["repo_node_id"] = ev.RepoNodeId, ["number"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                cancellationToken).ConfigureAwait(false);
        }

        var (rowGc, applied) = await UpsertAsync(ev, gcId, cancellationToken).ConfigureAwait(false);
        if (rowGc is null)
            return null;

        // The owner joins at create when one resolved then; otherwise (no owner yet, or the GC pre-dates this setting) at the first event that finds one.
        // Idempotent, so a replay adds nothing. Not tied to event content, so a stale event may add the owner too.
        await EnsureOwnerAsync(rowGc.Value, owner, cancellationToken).ConfigureAwait(false);

        // Agents named by this event join the GC (PROPOSED, doc 21): those that joined at create are skipped, the rest (agents beyond the
        // create cap included) are added now. A stale pull_request event is not trusted to name current members.
        if (!(ev.EventName == "pull_request" && !applied))
            await EnsureAgentsAsync(rowGc.Value, NamedLogins(ev), atCreate, cancellationToken).ConfigureAwait(false);

        return new GitHubPrApplyResult(rowGc.Value, created, applied);
    }

    /// <summary>
    /// The owner principal that is a member of PR GCs: the configured override, else (when <c>OwnerIsMember</c>) the one read from the
    /// database, else null (setting off, or no owner exists yet: skipped silently, retried at the next event).
    /// </summary>
    private async Task<Guid?> OwnerMemberAsync(CancellationToken ct)
    {
        if (options.OwnerPrincipalId is { } configured)
            return configured;
        return options.OwnerIsMember && ownerResolver is not null
            ? await ownerResolver.GetOwnerPrincipalIdAsync(ct).ConfigureAwait(false)
            : null;
    }

    private async Task EnsureOwnerAsync(Guid gcId, Guid? resolvedAtCreate, CancellationToken ct)
    {
        if (resolvedAtCreate is not null)
            return;
        if (await OwnerMemberAsync(ct).ConfigureAwait(false) is { } id && id != creator)
            await factory.AddOwnerAsync(gcId, id, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes each agent login that resolves to a registered agent a member of the PR GC. Idempotent: an agent that is already a
    /// member changes nothing (the factory's add is a no-op for a current member), so a replay or a repeated event adds no second row.
    /// Logins that are not agents are ignored. Used for the PR event's own named logins and for the agents an event wakes.
    /// </summary>
    internal async Task EnsureAgentsAsync(Guid gcId, IEnumerable<string> logins, IReadOnlyCollection<Guid> alreadyMembers, CancellationToken cancellationToken)
    {
        foreach (var login in logins.Where(static l => !string.IsNullOrWhiteSpace(l)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (await directory.ResolveAgentAsync(login, cancellationToken).ConfigureAwait(false) is { } agent && !alreadyMembers.Contains(agent))
                await factory.AddAgentAsync(gcId, agent, login, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(Guid? GcId, bool Applied)> UpsertAsync(GitHubEvent ev, Guid gcId, CancellationToken ct)
    {
        var isState = ev.EventName == "pull_request";
        // A new row needs the PR number; an existing row is only rewritten by a state event that is newer than what it holds.
        var insert = ev.Number is { } number ? RowFor(ev, gcId, number, isState) : null;
        var result = await store.UpsertAsync(
            ev.PrNodeId!,
            insert,
            state => isState && ShouldApply(ev, state) ? RowFor(ev, gcId, ev.Number ?? 1, true) : null,
            ct).ConfigureAwait(false);
        if (result is null)
            return (null, false);

        // A row first made by a comment-type event holds the epoch, so the first pull_request event is never "older" (see ShouldApply).
        return (result.GcId, (result.Inserted && isState) || result.Updated);
    }

    private static bool ShouldApply(GitHubEvent ev, GitHubPrRowState state)
    {
        var epoch = state.UpdatedAt == DateTimeOffset.UnixEpoch;
        return GitHubEventOrdering.ShouldApply(ev, epoch ? null : state.UpdatedAt, state.HeadSha);
    }

    /// <summary>The row as this event writes it. The state and the update time come only from a pull_request event.</summary>
    private static GitHubPrRow RowFor(GitHubEvent ev, Guid gcId, int number, bool isState) => new(
        ev.PrNodeId!,
        ev.RepoNodeId,
        number,
        gcId,
        ValidSha(ev.HeadSha),
        Truncate(NonBlank(ev.HeadRef), 1024),
        NonBlank(ev.BaseRef),
        isState ? StateOf(ev) : null,
        DraftOf(ev),
        isState ? ev.UpdatedAt : DateTimeOffset.UnixEpoch,
        Truncate(NonBlank(ev.Title), 1024),
        Truncate(NonBlank(ev.PrAuthorLogin), 256),
        ValidFullName(ev.RepoFullName),
        isState && ev.Action == "closed" && ev.Merged ? ev.UpdatedAt : null);

    /// <summary>The <c>owner/name</c> of the repo when it has that shape, else null (the table rejects anything else).</summary>
    private static string? ValidFullName(string? value) =>
        value is { Length: <= 512 } v && FullNameRegex().IsMatch(v) ? v : null;

    /// <summary>The PR state this event sets, or null to keep the stored one. The payload's own state wins over the action.</summary>
    internal static string? StateOf(GitHubEvent ev) =>
        NonBlank(ev.PrState) is { } s ? s.ToLowerInvariant()
        : ev.Action switch
        {
            "opened" or "reopened" => "open",
            "closed" => ev.Merged ? "merged" : "closed",
            _ => null,
        };

    private static bool? DraftOf(GitHubEvent ev) =>
        ev.Draft ?? ev.Action switch { "converted_to_draft" => true, "ready_for_review" => false, _ => null };

    private async Task<IReadOnlyList<Guid>> MembersAtCreateAsync(GitHubEvent ev, Guid? owner, CancellationToken ct)
    {
        var members = new List<Guid> { creator };
        if (bridge is { } b)
            members.Add(b);
        if (owner is { } o)
            members.Add(o);
        var agents = 0;
        foreach (var login in NamedLogins(ev))
        {
            if (agents >= options.MaxAgentMembersAtCreate)
            {
                LogCapped(logger, ev.PrNodeId!);
                break;
            }

            if (await directory.ResolveAgentAsync(login, ct).ConfigureAwait(false) is { } agent && !members.Contains(agent))
            {
                members.Add(agent);
                agents++;
            }
        }

        return [.. members.Distinct()];
    }

    /// <summary>The PR author, the assignees and the requested reviewers, once each. The mapper's inbox rows name the same logins.</summary>
    private static IEnumerable<string> NamedLogins(GitHubEvent ev) =>
        new[] { ev.PrAuthorLogin, ev.ReviewerLogin }.Concat(ev.AssigneeLogins)
            .Where(static l => !string.IsNullOrWhiteSpace(l)).Select(static l => l!).Distinct(StringComparer.OrdinalIgnoreCase);

    private static string TitleFor(GitHubEvent ev, int number) =>
        $"{ev.RepoFullName ?? ev.RepoNodeId}#{number} {ev.Title}".Trim();

    private static string? ValidSha(string? sha) => sha is not null && _sha.IsMatch(sha) ? sha : null;

    private static string? NonBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? Truncate(string? text, int max) => text is not null && text.Length > max ? text[..max] : text;

    [GeneratedRegex("^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")]
    private static partial Regex FullNameRegex();

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex ShaRegex();

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub event {EventId} names a PR that is not registered and carries no PR number; the PR GC is created by a later event.")]
    private static partial void LogNoNumber(ILogger logger, string eventId);

    [LoggerMessage(Level = LogLevel.Information, Message = "PR {PrNodeId} names more agents than the create cap; the rest are added by their own events.")]
    private static partial void LogCapped(ILogger logger, string prNodeId);
}

/// <summary>
/// Decorates the real sink: the PR GC and read model are brought up to date first, so the sink's directory finds the GC
/// (<c>github_pr.gc_id</c>). A throw leaves the event unprocessed and it is delivered again, which the service's idempotence allows.
/// </summary>
public sealed class GitHubPrGcEventSink(IGitHubEventSink inner, GitHubPrService prService) : IGitHubEventSink
{
    public async Task DeliverAsync(GitHubEventDelivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        var result = await prService.ApplyAsync(delivery.Event, cancellationToken).ConfigureAwait(false);

        // An agent that an effect on this PR wakes (review requested, assigned, mentioned, author of failed checks) must be a member to
        // read what woke it. External content targets the Inbox GC and never reaches here (PROPOSED, doc 21).
        if (result is { } applied && delivery.Apply)
        {
            var woken = delivery.Effects
                .Where(static e => !e.HardTaint && e.Entry is { Target.Kind: GcTargetKind.PullRequest })
                .SelectMany(static e => e.InboxItems)
                .Where(static i => i.Wakes && i.RecipientRole != InboxRecipientRole.Owner && !string.IsNullOrWhiteSpace(i.RecipientLogin))
                .Select(static i => i.RecipientLogin!);
            await prService.EnsureAgentsAsync(applied.GcId, woken, [], cancellationToken).ConfigureAwait(false);
        }

        await inner.DeliverAsync(delivery, cancellationToken).ConfigureAwait(false);
    }
}
