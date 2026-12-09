using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.TimeMachine;

/// <summary>
/// The replay projector (docs/design/26, section 4). Reads the GC log through <see cref="IGcLogReader"/>, so the viewer filter of
/// doc 01 applies to every entry, and folds events up to the effective seq. It writes nothing and calls no model.
/// </summary>
/// <remarks>
/// The effective seq is the requested seq clamped to the viewer's grant (<see cref="IGcReadAccess"/>) and to the GC's head.
/// Parts owned by other modules come from optional <see cref="IReplayFrameSource{T}"/> seams; a missing or failing source gives
/// an unavailable part, never a failed frame. Quarantined messages are flagged, and dropped for agent viewers
/// (quarantined entries are not delivered to agents, doc 01). Quarantine is matched by message identity, so a message that was
/// quarantined stays quarantined in every later version of it.
/// </remarks>
public sealed class ReplayProjector(
    IGcLogReader reader,
    IGcReadAccess access,
    IKanbanReplaySource? kanban = null,
    IVaultReplaySource? vault = null,
    ISoulReplaySource? souls = null,
    IReputationReplaySource? reputation = null) : IReplayProjector
{
    private const int _pageSize = 1_000;

    // Fold checkpoints (docs/design/26 section 4, scaling): scrubbing forward continues from the nearest earlier fold instead of
    // reading the log from seq 0 on every frame. A checkpoint is keyed by GC, viewer and the viewer's grant, so a narrowed or
    // revoked grant never reuses what a wider one saw, and it holds only this viewer's filtered view. The cache is bounded.
    private const int _maxCachedViews = 32;
    private const int _checkpointsPerView = 4;

    private readonly Lock _cacheLock = new();
    private readonly Dictionary<(Guid Gc, Guid Viewer, PrincipalKind Kind, GcReadGrant Grant), List<FoldState>> _checkpoints = [];
    private readonly Queue<(Guid Gc, Guid Viewer, PrincipalKind Kind, GcReadGrant Grant)> _viewOrder = new();

    /// <inheritdoc />
    public async Task<ReplayFrame> ProjectAsync(ReplayCursor cursor, GcPrincipal viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);

        var grant = await access.GetGrantAsync(cursor.GcId, viewer, ct).ConfigureAwait(false);
        if (!grant.Allowed)
            throw new GcAccessDeniedException(cursor.GcId);

        var head = await reader.GetHeadSeqAsync(cursor.GcId, ct).ConfigureAwait(false);
        var effective = Math.Max(0, Math.Min(cursor.Seq, head));
        if (grant.ThroughSeq is { } through)
            effective = Math.Min(effective, Math.Max(0, through));

        var messages = await FoldAsync(cursor.GcId, effective, viewer, grant, ct).ConfigureAwait(false);

        return new ReplayFrame(
            cursor,
            effective,
            Clamped: effective < cursor.Seq,
            messages,
            await LoadAsync(kanban, "Kanban module not installed", cursor.GcId, effective, viewer, ct).ConfigureAwait(false),
            await LoadAsync(vault, "Vault module not installed", cursor.GcId, effective, viewer, ct).ConfigureAwait(false),
            await LoadAsync(souls, "Soul versions not installed", cursor.GcId, effective, viewer, ct).ConfigureAwait(false),
            await LoadAsync(reputation, "Reputation not installed", cursor.GcId, effective, viewer, ct).ConfigureAwait(false));
    }

    private async Task<List<ReplayMessage>> FoldAsync(Guid gcId, long effective, GcPrincipal viewer, GcReadGrant grant, CancellationToken ct)
    {
        var key = (gcId, viewer.Id, viewer.Kind, grant);
        var state = TakeCheckpoint(key, effective) ?? new FoldState();
        var after = state.Covered;
        var from = grant.FromSeq ?? 0;

        var stop = false;
        while (!stop && after < effective)
        {
            var limit = (int)Math.Min(_pageSize, effective - after);
            var read = 0;
            await foreach (var e in reader.ReadAsync(gcId, after, limit, viewer, ct).ConfigureAwait(false))
            {
                // Defensive: a reader that returns past the cursor must not leak later history into the frame.
                if (e.Seq > effective)
                {
                    stop = true;
                    break;
                }

                // Seq is gap-free (doc 01), and the reader filters nothing inside a grant. A skipped seq means a lost or hidden
                // event, so the frame would show a state the company never had: fail loud. A grant that starts later (a DM access
                // grant reads forward from its grant seq) may legitimately begin above the cursor.
                var expected = Math.Max(after + 1, from);
                if (e.Seq != expected)
                    throw new ReplayGapException(gcId, expected, e.Seq);

                after = e.Seq;
                read++;

                if (e.Kind == GcEventKinds.Quarantine && e.TargetSeq is { } target)
                {
                    // The target is an event seq already read (a quarantine event follows its target in the log).
                    if (state.MessageOfSeq.TryGetValue(target, out var targetMessage))
                        state.Quarantined.Add(targetMessage);
                }
                else if ((e.Kind == GcEventKinds.Message || e.Kind == GcEventKinds.MessageEdit) && e.MessageId is { } id)
                {
                    state.MessageOfSeq[e.Seq] = id;
                    if (e.SourceTrust == SourceTrust.Quarantined)
                        state.Quarantined.Add(id);
                    var first = state.Latest.TryGetValue(id, out var prior) ? prior.FirstSeq : e.Seq;
                    if (!state.Latest.TryGetValue(id, out prior) || (e.Version ?? 1) >= (prior.Event.Version ?? 1))
                        state.Latest[id] = (e, first);
                }
            }

            // The head said more events exist up to the effective seq, so an empty page is a truncated log, unless the grant
            // starts above where the fold would continue.
            if (!stop && read == 0)
            {
                var expected = Math.Max(after + 1, from);
                if (expected <= effective)
                    throw new ReplayGapException(gcId, expected, null);
                break;
            }
        }

        // Only a fold that read every event up to the effective seq is a checkpoint; a stopped fold is not.
        if (!stop)
        {
            state.Covered = effective;
            StoreCheckpoint(key, state);
        }

        return Project(state, viewer);
    }

    private static List<ReplayMessage> Project(FoldState state, GcPrincipal viewer)
    {
        var result = new List<ReplayMessage>(state.Latest.Count);
        foreach (var (id, (e, firstSeq)) in state.Latest.OrderBy(kv => kv.Value.FirstSeq))
        {
            var isQuarantined = state.Quarantined.Contains(id);
            if (isQuarantined && viewer.Kind == PrincipalKind.Agent)
                continue;
            var version = e.Version ?? 1;
            result.Add(new ReplayMessage(id, e.AuthorId, firstSeq, e.Seq, version, version > 1, isQuarantined, e.PayloadJson, e.CreatedAt));
        }

        return result;
    }

    /// <summary>A private copy of the nearest checkpoint at or before <paramref name="effective"/>, or null.</summary>
    private FoldState? TakeCheckpoint((Guid, Guid, PrincipalKind, GcReadGrant) key, long effective)
    {
        lock (_cacheLock)
        {
            if (!_checkpoints.TryGetValue(key, out var list))
                return null;
            FoldState? best = null;
            foreach (var c in list)
            {
                if (c.Covered <= effective && (best is null || c.Covered > best.Covered))
                    best = c;
            }

            return best?.Clone();
        }
    }

    private void StoreCheckpoint((Guid Gc, Guid Viewer, PrincipalKind Kind, GcReadGrant Grant) key, FoldState state)
    {
        var copy = state.Clone();
        lock (_cacheLock)
        {
            if (!_checkpoints.TryGetValue(key, out var list))
            {
                while (_checkpoints.Count >= _maxCachedViews && _viewOrder.TryDequeue(out var oldest))
                    _checkpoints.Remove(oldest);
                list = [];
                _checkpoints[key] = list;
                _viewOrder.Enqueue(key);
            }

            list.RemoveAll(c => c.Covered == copy.Covered);
            list.Add(copy);
            if (list.Count > _checkpointsPerView)
                list.Remove(list.MinBy(c => c.Covered)!);
        }
    }

    /// <summary>The running fold of a log prefix: the newest version of each message, quarantine by message, and how far it read.</summary>
    private sealed class FoldState
    {
        public Dictionary<Guid, (GcEvent Event, long FirstSeq)> Latest { get; private init; } = [];

        public HashSet<Guid> Quarantined { get; private init; } = [];

        public Dictionary<long, Guid> MessageOfSeq { get; private init; } = [];

        public long Covered { get; set; }

        public FoldState Clone() => new()
        {
            Latest = new Dictionary<Guid, (GcEvent, long)>(Latest),
            Quarantined = [.. Quarantined],
            MessageOfSeq = new Dictionary<long, Guid>(MessageOfSeq),
            Covered = Covered,
        };
    }

    private static async Task<ReplayPart<T>> LoadAsync<T>(
        IReplayFrameSource<T>? source, string missingReason, Guid gcId, long seq, GcPrincipal viewer, CancellationToken ct)
    {
        if (source is null)
            return ReplayPart.Unavailable<T>(missingReason);
        try
        {
            return ReplayPart.Available(await source.GetAsync(gcId, seq, viewer, ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Degrade, do not fail the frame. The reason names no detail: source errors may carry data the viewer may not see.
            return ReplayPart.Unavailable<T>("Source failed");
        }
    }
}
