using System.Security.Cryptography;
using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Mentions;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Write;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Agents.Turns.Posting;

/// <summary>
/// Posts an agent's final text into a GC through the GC log writer (docs/design/06 "Turn loop" step 5). The message lands in the
/// log like any other message: author kind agent, source trust agent (soft taint, DECISIONS-LOG round 2), body sealed by
/// <see cref="IGcBodyCodec"/>.
/// </summary>
/// <remarks>
/// The client message id is <c>turn:{turnId}:{sha256(text)}</c>. The writer is idempotent by (GC, author, client message id), so a
/// retry of the same turn with the same text returns the original event and writes nothing. Keying on the text as well as the
/// turn means a second, different post in the same turn is not silently swallowed as a duplicate.
/// </remarks>
/// <remarks>
/// What applies to an agent post, in order:
/// <list type="number">
/// <item>Loop guard (<see cref="ILoopGuard"/>): the post is recorded as an agent message with its mention depth. On a trip nothing is
/// appended and <see cref="AgentPostRefusedException"/> is thrown.</item>
/// <item>Mentions, when an <see cref="IGcMentionDirectory"/> is registered: "@handle" tokens are parsed against the GC's active
/// members (<see cref="AgentMentionParser"/>), validated (<see cref="MentionValidator"/>, author = the agent), and the accepted
/// targets go into <see cref="AppendRequest.Mentions"/>. Without a directory the post carries no mentions.</item>
/// <item>Inbox rows for the accepted mentions (<see cref="InboxPlanner"/>, <see cref="IInboxRowWriter"/>) after the append. A
/// self-mention gets no inbox row.</item>
/// <item>Soul stamp: the agent's Soul version is resolved once through <see cref="ISoulBindings"/> and written with the event. An
/// agent with no resolvable Soul is refused (<see cref="AgentPostUnboundException"/>) unless
/// <see cref="GcAgentPostOptions.RequireSoulBinding"/> is off.</item>
/// <item>On a loop-guard trip, <see cref="ILoopTripHandler"/> (when registered) writes <c>guard_event</c>, a system notice in the GC
/// and the Psych Ward admission before the refusal is thrown.</item>
/// </list>
/// One narrow race is accepted: the Soul is resolved before the append, so a retry of a post whose commit outcome was lost, made after
/// the agent was retired, is refused as unbound although the original message exists. The turn is then marked refused and its
/// items are released; the original post stays in the log. A retired agent stops posting at its next wake, not mid-turn.
/// Mention depth is tracked by <see cref="MentionDepthLedger"/> (process-local, PROPOSED, doc 06 "Loop guards"): <c>GcMessage</c> has no
/// parent field, so the sink remembers the depth of the posts it wrote and a turn woken by one of them posts one hop deeper. A restart forgets the
/// chains (depth restarts at 1), which only loosens the guard. The broadcast handles @here and @all are handled by <see cref="BroadcastMentionService"/>: when the policy and the hourly rate allow
/// it, every active member except the author becomes a mention target, so the inbox rows are the ordinary mention rows (agents wake,
/// humans have no inbox row). A broadcast that is not allowed, or whose setting or counter cannot answer, is posted as plain text
/// with no broadcast mentions and is not refused. Without a <see cref="BroadcastMentionService"/> broadcasts are ignored.
/// <c>AddGcAgentPostSink</c> registers <c>SqlGcMentionDirectory</c>, which reads handles from
/// <c>principal_handle</c>; a member without a handle cannot be mentioned.
/// </remarks>
public sealed class GcAgentPostSink : IAgentRefPostSink
{
    /// <summary>Prefix of the client message id that makes an agent post idempotent per turn.</summary>
    public const string ClientMsgIdPrefix = "turn:";

    private readonly IGcLogWriter _writer;
    private readonly IGcBodyCodec _bodyCodec;
    private readonly ILoopGuard _loopGuard;
    private readonly ISoulBindings _souls;
    private readonly IGcMentionDirectory? _directory;
    private readonly IInboxRowWriter? _inbox;
    private readonly ILoopTripHandler? _trips;
    private readonly GcAgentPostOptions _options;
    private readonly IGcMessageLimit? _limit;
    private readonly BroadcastMentionService? _broadcast;
    private readonly Microsoft.Extensions.Logging.ILogger? _log;
    private readonly MentionDepthLedger _depths = new();

    /// <summary>Creates the sink.</summary>
    /// <param name="writer">The GC log writer.</param>
    /// <param name="bodyCodec">Seals the message body.</param>
    /// <param name="loopGuard">Checked before every post. Required: a sink without a guard cannot be built.</param>
    /// <param name="souls">Resolves the Soul version each post is stamped with. Required: a sink cannot be built without one.</param>
    /// <param name="directory">Finds mention targets. Null posts with no mentions.</param>
    /// <param name="inbox">Writes inbox rows for accepted mentions. Required with <paramref name="directory"/>.</param>
    /// <param name="trips">Records a loop-guard trip (guard_event, system notice, Psych Ward). Null records nothing.</param>
    /// <param name="options">Post settings. Null uses the defaults (Soul binding required).</param>
    /// <param name="limit">The message size cap (<c>gc.message_max_bytes</c>). Null uses <see cref="GcLimits.MaxMessageBytes"/>.</param>
    /// <param name="broadcast">Decides @here and @all. Null ignores broadcasts.</param>
    /// <param name="refs">Kept for compatibility; the attachments of <see cref="PostWithRefsAsync"/> now travel in the <see cref="AppendRequest"/> and this is not called.</param>
    /// <param name="log">Logs an attachment the sink dropped before the append.</param>
    /// <exception cref="ArgumentException">A directory is given without an inbox writer.</exception>
    public GcAgentPostSink(
        IGcLogWriter writer,
        IGcBodyCodec bodyCodec,
        ILoopGuard loopGuard,
        ISoulBindings souls,
        IGcMentionDirectory? directory = null,
        IInboxRowWriter? inbox = null,
        ILoopTripHandler? trips = null,
        GcAgentPostOptions? options = null,
        IGcMessageLimit? limit = null,
        BroadcastMentionService? broadcast = null,
        IAgentPostRefWriter? refs = null,
        Microsoft.Extensions.Logging.ILogger<GcAgentPostSink>? log = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(bodyCodec);
        ArgumentNullException.ThrowIfNull(loopGuard);
        ArgumentNullException.ThrowIfNull(souls);
        if (directory is not null && inbox is null)
            throw new ArgumentException("Mention inbox rows need an inbox row writer.", nameof(inbox));

        _writer = writer;
        _bodyCodec = bodyCodec;
        _loopGuard = loopGuard;
        _souls = souls;
        _directory = directory;
        _inbox = inbox;
        _trips = trips;
        _options = options ?? new GcAgentPostOptions();
        _limit = limit;
        _broadcast = broadcast;
        _log = log;
    }

    /// <inheritdoc />
    /// <exception cref="AgentPostRefusedException">A loop guard tripped. Nothing was appended.</exception>
    public Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken cancellationToken) =>
        PostAsync(agentId, turnId, gcId, text, new AgentPostOrigin(null, null), cancellationToken);

    /// <inheritdoc />
    /// <exception cref="AgentPostRefusedException">A loop guard tripped. Nothing was appended.</exception>
    public async Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, CancellationToken cancellationToken) =>
        await PostCoreAsync(agentId, turnId, gcId, text, origin, [], cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    /// <exception cref="AgentPostRefusedException">A loop guard tripped. Nothing was appended.</exception>
    public async Task<AgentPostResult> PostWithRefsAsync(
        Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, IReadOnlyList<AgentPostRef> refs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(refs);
        // The attachments ride in the append (doc 01 "References in one transaction"): the message and its refs are written or not at all.
        var result = await PostCoreAsync(agentId, turnId, gcId, text, origin, PlanRefs(refs, gcId), cancellationToken).ConfigureAwait(false);
        return new AgentPostResult(result.Seq, result.Duplicate);
    }

    // Drops what the writer can never accept (unknown kind, blob, empty or too long id), keeps the first of each (kind, id), caps the count.
    private List<AppendRef> PlanRefs(IReadOnlyList<AgentPostRef> refs, string gcId)
    {
        var planned = new List<AppendRef>();
        foreach (var r in refs.DistinctBy(x => (x.Kind, x.Id)))
        {
            var droppable = r.Kind is null || !AppendRef.Kinds.Contains(r.Kind) || r.Kind == "blob"
                || string.IsNullOrWhiteSpace(r.Id) || r.Id.Length > AppendRef.MaxIdLength;
            if (droppable || planned.Count >= AppendRef.MaxPerMessage)
            {
                if (_log is not null)
                    GcAgentPostSinkLog.RefDropped(_log, gcId, r.Kind ?? string.Empty);
                continue;
            }

            planned.Add(new AppendRef(r.Kind!, r.Id, string.IsNullOrWhiteSpace(r.SnapshotJson) ? "{}" : r.SnapshotJson));
        }

        return planned;
    }

    private async Task<AppendResult> PostCoreAsync(Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, IReadOnlyList<AppendRef> refs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentException.ThrowIfNullOrWhiteSpace(gcId);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var maxBytes = GcLimits.MaxMessageBytes;
        if (_limit is not null)
        {
            try
            {
                maxBytes = Math.Min(maxBytes, await _limit.MaxBytesAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A limit that cannot answer leaves the ceiling in force.
            }
        }
        if (System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
            throw new ArgumentException($"Agent post text is longer than {maxBytes} bytes.", nameof(text));
        if (!Guid.TryParse(gcId, out var gcGuid))
            throw new ArgumentException("The GC id must be a GUID.", nameof(gcId));

        // The Soul version the turn runs under, resolved once for this post and before the guard, so a refused unbound post is not counted as a message. An agent with no Soul has no identity to stamp.
        var soul = await _souls.ResolveAsync(agentId, cancellationToken).ConfigureAwait(false);
        if (soul is null && _options.RequireSoulBinding)
            throw new AgentPostUnboundException(agentId);

        // Mentions are read before the guard because the chain depth needs to know whether this post hands the thread on (read only; nothing is written yet).
        var mentions = await ResolveMentionsAsync(agentId, gcGuid, text, cancellationToken).ConfigureAwait(false);

        // Mention depth (PROPOSED, doc 06 "Loop guards"): a post that mentions someone other than its author is one hop deeper than the line
        // that woke the turn. A post with no mention ends the chain (depth 0). GcMessage has no parent, so the depth of earlier lines comes from the ledger.
        var depth = mentions.Targets.Any(t => t != agentId) ? _depths.DepthOf(origin, gcGuid) + 1 : 0;
        var verdict = _loopGuard.Check(new AgentMessage(gcGuid, agentId.ToString("D"), depth));
        if (verdict.Tripped)
        {
            var kind = verdict.Kind ?? throw new InvalidOperationException("A tripped verdict has no kind.");
            await RecordTripAsync(gcGuid, kind, verdict, cancellationToken).ConfigureAwait(false);
            throw new AgentPostRefusedException(kind, verdict.Reason);
        }

        // Seal before the append, under the agent's own key (docs/design/04 Question 2).
        var body = await _bodyCodec.SealAsync(agentId, text, cancellationToken).ConfigureAwait(false);
        var request = new AppendRequest(
            gcGuid,
            GcEventKinds.Message,
            AuthorKind.Agent,
            agentId,
            SourceTrust.Agent,
            ClientMsgId(turnId, text))
        {
            Message = body,
            Mentions = mentions.Targets,
            Soul = soul,
            TurnId = turnId,
            Refs = refs,
        };
        var result = await _writer.AppendAsync(request, cancellationToken).ConfigureAwait(false);
        if (depth > 0)
            _depths.Record(gcGuid, result.Seq, depth);

        if (mentions.Accepted is { } accepted && _inbox is not null)
        {
            // GcRecord carries the GC's type and archive state for other planners; the mention planner reads only the id.
            var gc = new GcRecord(gcGuid, null, string.Empty, null);
            var rows = InboxPlanner.PlanMentionInbox(gc, result.Seq, accepted, agentId);
            await _inbox.WriteAsync(rows, cancellationToken).ConfigureAwait(false);
            // A retried post (duplicate) writes the same idempotent rows again but is not counted a second time.
            if (!result.Duplicate && _broadcast is not null && mentions.Broadcast is { } outcome)
                _broadcast.RecordUsed(gcGuid, new GcViewer(agentId, PrincipalKind.Agent), outcome);
        }

        return result;
    }

    // A trip is reported before the refusal. The handler runs each of its steps independently and logs a failed one; whatever it
    // does or fails to do, the post stays refused.
    private async Task RecordTripAsync(Guid gcId, GuardKind kind, GuardVerdict verdict, CancellationToken cancellationToken)
    {
        if (_trips is null)
            return;

        var agents = verdict.AgentIds.Select(id => Guid.TryParse(id, out var parsed) ? parsed : (Guid?)null).OfType<Guid>().Distinct().Order().ToList();
        await _trips.HandleAsync(new LoopTrip(gcId, GuardKindName(kind), verdict.Reason, agents), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The lowercase snake_case name a guard is logged under in <c>guard_event.kind</c>.</summary>
    public static string GuardKindName(GuardKind kind) => kind switch
    {
        GuardKind.PingPong => "ping_pong",
        GuardKind.MentionDepth => "mention_depth",
        GuardKind.WakesPerHour => "wakes_per_hour",
        GuardKind.ThreadAgentMessages => "thread_agent_messages",
        GuardKind.RepeatToolCall => "repeat_tool_call",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown guard kind."),
    };

    /// <summary>The idempotency key for one turn's post of <paramref name="text"/>.</summary>
    public static string ClientMsgId(Guid turnId, string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        return $"{ClientMsgIdPrefix}{turnId:D}:{hash}";
    }

    /// <summary>Parses and validates the mentions of one post. With no directory, returns no targets and no accepted set.</summary>
    private async Task<(IReadOnlyList<Guid> Targets, IReadOnlyList<AcceptedMention>? Accepted, BroadcastOutcome? Broadcast)> ResolveMentionsAsync(
        Guid agentId,
        Guid gcId,
        string text,
        CancellationToken cancellationToken)
    {
        if (_directory is null)
            return ([], null, null);

        var roster = await _directory.LoadAsync(gcId, cancellationToken).ConfigureAwait(false);
        var scan = AgentMentionParser.Scan(text, roster.ActiveMembers);
        var active = roster.ActiveMembers.Select(m => m.PrincipalId).ToHashSet();
        var validation = MentionValidator.Validate(text, scan.Spans, active, roster.OwnerId, agentId);
        var accepted = validation.Accepted.ToList();
        BroadcastOutcome? broadcast = null;
        if (_broadcast is not null && scan.Broadcasts.Count > 0)
        {
            broadcast = await _broadcast.EvaluateAsync(gcId, new GcViewer(agentId, PrincipalKind.Agent), text, active, cancellationToken).ConfigureAwait(false);
            // Offsets 0 and length 0: a broadcast target has no span in the text.
            accepted.AddRange(broadcast.Targets.Select(t => new AcceptedMention(t, 0, 0)));
        }

        var targets = accepted.Select(a => a.TargetPrincipalId).Distinct().ToList();
        return (targets, accepted, broadcast);
    }
}

internal static partial class GcAgentPostSinkLog
{
    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "An attachment of kind '{Kind}' for the agent post in {GcId} cannot be written (unknown kind, blob, bad id or over the cap) and was dropped.")]
    public static partial void RefDropped(Microsoft.Extensions.Logging.ILogger logger, string gcId, string kind);
}
