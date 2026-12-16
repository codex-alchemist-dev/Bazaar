using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Gc.Wire;

/// <summary>Maps the wire's principal kind (<c>owner</c>, <c>human</c>, <c>agent</c>) onto the GC model.</summary>
internal static class GcWirePrincipals
{
    public static PrincipalKind KindOf(PrincipalRef principal) => principal.GcKind();

    public static GcPrincipal PrincipalOf(PrincipalRef principal) =>
        new(principal.Id, KindOf(principal), string.Empty);
}

/// <summary>
/// <c>subscribe</c>: opens the requested streams on this connection's subscription session. The per-stream results go back
/// in the response; the replay starts after it is queued, so the client sees the answer before the first event.
/// </summary>
public sealed class SubscribeHandler : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.Subscribe;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<Subscribe>();
        // A null entry in the stream list is a malformed payload, not a server fault: answer bad_request rather than letting the
        // null reach the subscription engine (which would throw and look like an internal error). A missing list is a subscribe to nothing.
        if (request.Streams is not null && request.Streams.Any(static s => s is null))
            return WireReply.Fail(WireErrorCodes.BadRequest, "A subscribe needs a list of streams.");

        var session = context.Connection.Subscriptions;
        if (session is null)
            return WireReply.Fail(WireErrorCodes.Unsupported, "This server has no subscription engine.");

        var outcome = await session.SubscribeAsync(request, cancellationToken).ConfigureAwait(false);
        return WireReply.OkThen(context.Connection.Codec, outcome.Result, outcome.StartAsync);
    }
}

/// <summary>
/// <c>gc.send</c>: appends a message to a GC. The envelope id is the idempotency key (the request layer answers a repeat with the
/// original). Denied and missing GCs get the same answer. The commit notifies listeners, so subscribers receive the message
/// through the dispatcher; this handler does not fan out.
/// </summary>
public sealed class GcSendHandler(IGcLogWriter writer, IGcBodyCodec bodies, IGcWriteAccess access, Bazaar.Server.Gc.Mentions.IInboxRowWriter inbox, Cdax.Settings.ISettingStore? settings = null, Bazaar.Server.Gc.Mentions.BroadcastMentionService? broadcast = null, IEnumerable<Bazaar.Server.Gc.Mentions.IGcHumanMessageObserver>? humanObservers = null, IEnumerable<Bazaar.Server.Gc.Refs.IEntryRefSnapshotResolver>? resolvers = null) : IWireRequestHandler
{
    /// <inheritdoc />
    public string Type => WireTypes.GcSend;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<GcSend>();
        var principal = context.Connection.Principal;
        var clientMsgId = context.Request.Id;

        if (string.IsNullOrWhiteSpace(request.Text))
            return WireReply.Fail(WireErrorCodes.BadRequest, "Message text is empty.");
        // The UTF-8 byte cap is the setting gc.message_max_bytes (the same one gc.edit enforces), checked before anything is stored.
        if (Encoding.UTF8.GetByteCount(request.Text) > await GcSettings.MessageMaxBytesAsync(settings, cancellationToken).ConfigureAwait(false))
            return WireReply.Fail(WireErrorCodes.BadRequest, "Message text is too long.");
        if (string.IsNullOrEmpty(clientMsgId))
            return WireReply.Fail(WireErrorCodes.BadRequest, "A send needs a request id.");

        var viewer = GcWirePrincipals.PrincipalOf(principal);
        if (!await access.CanWriteAsync(request.GcId, viewer, cancellationToken).ConfigureAwait(false))
            return WireReply.Fail(WireErrorCodes.NotFound);

        // Attachments (wire 1.6, doc 01 "References in one transaction"): any refusal here writes nothing.
        var attachments = await ResolveRefsAsync(request.Refs, principal.Id, cancellationToken).ConfigureAwait(false);
        if (attachments.Error is { } refError)
            return WireReply.Fail(WireErrorCodes.BadRequest, refError);

        var mentions = (request.Mentions ?? []).Distinct().ToList();
        var accepted = new List<Bazaar.Server.Gc.Mentions.AcceptedMention>();
        if (request.MentionSpans is { Count: > 0 })
        {
            // Structured spans (wire 1.4, doc 01 "Mentions"): derive the mentions from the valid spans. An invalid span is dropped and
            // its text stays plain; the send does not fail. The id list is ignored when spans are present.
            var active = await access.LoadActiveMemberIdsAsync(request.GcId, cancellationToken).ConfigureAwait(false);
            var spans = request.MentionSpans
                .Where(s => s.Start >= 0 && s.Length > 0 && (long)s.Start + s.Length <= request.Text.Length && request.Text[s.Start] == '@')
                .Select(s => new Bazaar.Server.Gc.Mentions.MentionSpan(s.Start, s.Length, s.PrincipalId))
                .ToList();
            var validation = Bazaar.Server.Gc.Mentions.MentionValidator.Validate(request.Text, spans, active, Guid.Empty, viewer.Id);
            accepted.AddRange(validation.Accepted);
            mentions = validation.Accepted.Select(a => a.TargetPrincipalId).Distinct().ToList();
        }
        else if (mentions.Count > 0)
        {
            var active = await access.LoadActiveMemberIdsAsync(request.GcId, cancellationToken).ConfigureAwait(false);
            if (mentions.Any(m => !active.Contains(m)))
                return WireReply.Fail(WireErrorCodes.BadRequest, "A mention names someone who is not an active member.");
        }

        // @here and @all: allowed for the owner, and for agents within the policy and rate; a human co-member's, an over-limit or an
        // unanswerable check leaves the text plain with no broadcast mentions (docs/design/01 "Mentions"). Not an error.
        Bazaar.Server.Gc.Mentions.BroadcastOutcome? broadcastOutcome = null;
        if (broadcast is not null && request.Text.Contains('@', StringComparison.Ordinal))
        {
            var members = await access.LoadActiveMemberIdsAsync(request.GcId, cancellationToken).ConfigureAwait(false);
            broadcastOutcome = await broadcast.EvaluateAsync(request.GcId, new Bazaar.Server.Gc.Model.GcViewer(viewer.Id, viewer.Kind), request.Text, members, cancellationToken).ConfigureAwait(false);
            if (broadcastOutcome.Applies)
                mentions = mentions.Union(broadcastOutcome.Targets).ToList();
        }

        var kind = viewer.Kind;
        var body = await bodies.SealAsync(principal.Id, request.Text, cancellationToken).ConfigureAwait(false);
        var append = new AppendRequest(
            request.GcId,
            GcEventKinds.Message,
            kind switch
            {
                PrincipalKind.Owner => AuthorKind.Owner,
                PrincipalKind.Agent => AuthorKind.Agent,
                _ => AuthorKind.Human,
            },
            principal.Id,
            kind switch
            {
                // The server sets provenance from the authenticated session; the client never does (doc 15).
                PrincipalKind.Owner => SourceTrust.Owner,
                PrincipalKind.Agent => SourceTrust.Agent,
                _ => SourceTrust.MemberHuman,
            },
            clientMsgId)
        {
            Message = body,
            Mentions = mentions,
            ReplyToSeq = request.ReplyToN,
            Refs = attachments.Refs,
        };

        try
        {
            var result = await writer.AppendAsync(append, cancellationToken).ConfigureAwait(false);
            // A person's message resets the thread's loop-guard counts. It runs before the mention rows are written, so the reset is in place before
            // any agent the message mentions can wake and answer.
            if (kind != PrincipalKind.Agent && humanObservers is not null)
            {
                foreach (var observer in humanObservers)
                {
                    try
                    {
                        observer.OnHumanMessage(request.GcId);
                    }
                    catch (Exception)
                    {
                        // An observer never fails the send.
                    }
                }
            }

            if (mentions.Count > 0)
            {
                // A human @mention wakes the mentioned agents. The write is idempotent per (recipient, message), so a
                // retried send with the same request id writes the same rows again and wakes nobody twice.
                foreach (var m in mentions.Where(m => accepted.All(a => a.TargetPrincipalId != m)))
                    accepted.Add(new Bazaar.Server.Gc.Mentions.AcceptedMention(m, 0, 0));
                var gcRecord = new Bazaar.Server.Gc.Model.GcRecord(request.GcId, null, string.Empty, null);
                var rows = Bazaar.Server.Gc.Mentions.InboxPlanner.PlanMentionInbox(gcRecord, result.Seq, accepted, principal.Id);
                await inbox.WriteAsync(rows, cancellationToken).ConfigureAwait(false);
                if (broadcast is not null && broadcastOutcome is not null && !result.Duplicate)
                    broadcast.RecordUsed(request.GcId, new Bazaar.Server.Gc.Model.GcViewer(viewer.Id, viewer.Kind), broadcastOutcome);
            }

            // A message's first version: n and ev are the same seq (doc 02, sequence numbers).
            return WireReply.Ok(context.Connection.Codec, new GcSendResult(result.Seq, result.Seq));
        }
        catch (GcNotFoundException)
        {
            return WireReply.Fail(WireErrorCodes.NotFound);
        }
        catch (GcArchivedException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The GC is archived.");
        }
    }

    private async Task<(IReadOnlyList<AppendRef> Refs, string? Error)> ResolveRefsAsync(IReadOnlyList<WirePostRef>? refs, Guid posterId, CancellationToken ct)
    {
        if (refs is null || refs.Count == 0)
            return ([], null);
        var max = await GcSettings.RefsMaxPerMessageAsync(settings, ct).ConfigureAwait(false);
        if (refs.Count > max)
            return ([], $"A message carries at most {max} attachments.");

        // The first resolver registered for a kind wins.
        var byKind = new Dictionary<string, Bazaar.Server.Gc.Refs.IEntryRefSnapshotResolver>(StringComparer.Ordinal);
        foreach (var resolver in resolvers ?? [])
            byKind.TryAdd(resolver.Kind, resolver);

        var seen = new HashSet<(string, string)>();
        var planned = new List<AppendRef>(refs.Count);
        foreach (var r in refs)
        {
            // `approval` is written only by the approval notices module (doc 01, PROPOSED), never by a person's post.
            if (r is null || r.Kind is null || !Bazaar.Server.Gc.Refs.EntryRefKinds.IsKnown(r.Kind) || r.Kind == Bazaar.Server.Gc.Refs.EntryRefKinds.Approval)
                return ([], "An attachment has an unknown kind.");
            if (string.IsNullOrEmpty(r.Id) || r.Id.Length > AppendRef.MaxIdLength)
                return ([], $"An attachment id must be 1 to {AppendRef.MaxIdLength} characters.");
            if (!seen.Add((r.Kind, r.Id)))
                return ([], "An attachment is listed twice.");
            if (r.Kind == Bazaar.Server.Gc.Refs.EntryRefKinds.Pr
                && !(Uri.TryCreate(r.Id, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
                return ([], "A pull request attachment needs an absolute https URL.");

            string snapshot;
            if (byKind.TryGetValue(r.Kind, out var resolverForKind))
            {
                // Null means the target is missing or the poster may not see it: refuse, and say no more than that.
                snapshot = await resolverForKind.ResolveAsync(r.Id, posterId, r.MediaType, r.Name, ct).ConfigureAwait(false) ?? string.Empty;
                if (snapshot.Length == 0)
                    return ([], "An attachment could not be found.");
            }
            else if (r.Kind == Bazaar.Server.Gc.Refs.EntryRefKinds.Blob)
            {
                return ([], "Blob attachments are not available on this server.");
            }
            else
            {
                snapshot = "{}";
            }

            planned.Add(new AppendRef(r.Kind, r.Id, snapshot));
        }

        return (planned, null);
    }
}

/// <summary><c>gc.history</c>: older message entries, for paging back past a hole or a <c>resync</c>.</summary>
public sealed class GcHistoryHandler(IGcHistorySource source, IGcReadAccess access) : IWireRequestHandler
{
    /// <summary>Largest page a client may ask for.</summary>
    public const int MaxPage = 200;

    /// <inheritdoc />
    public string Type => WireTypes.GcHistory;

    /// <inheritdoc />
    public async ValueTask<WireReply> HandleAsync(WireRequestContext context, CancellationToken cancellationToken)
    {
        var request = context.Payload<GcHistory>();
        if (request.Limit < 1 || request.Limit > MaxPage)
            return WireReply.Fail(WireErrorCodes.BadRequest, $"Limit must be between 1 and {MaxPage}.");

        // Only a full grant reads history. A limited (former member) grant is denied, the same as a missing GC.
        var grant = await access.GetGrantAsync(request.GcId, GcWirePrincipals.PrincipalOf(context.Connection.Principal), cancellationToken)
            .ConfigureAwait(false);
        if (!grant.IsFull)
            return WireReply.Fail(WireErrorCodes.NotFound);

        var page = await source.ReadHistoryAsync(request.GcId, request.Before, request.Limit, cancellationToken).ConfigureAwait(false);
        return WireReply.Ok(context.Connection.Codec, page);
    }
}
