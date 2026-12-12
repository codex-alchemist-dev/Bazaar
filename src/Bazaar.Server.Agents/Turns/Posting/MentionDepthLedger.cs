using System.Collections.Concurrent;

namespace Bazaar.Server.Agents.Turns.Posting;

/// <summary>
/// Remembers the nested @mention depth of the agent posts the sink wrote, keyed by (GC, seq) (PROPOSED, doc 06 "Loop guards"). A turn
/// woken by one of those lines posts one hop deeper. Process-local and bounded: the oldest entries go first, and a restart forgets every
/// chain, which can only loosen the guard.
/// </summary>
public sealed class MentionDepthLedger
{
    /// <summary>The most entries kept.</summary>
    public const int Capacity = 4096;

    private readonly ConcurrentDictionary<(Guid GcId, long Seq), int> _depths = new();
    private readonly ConcurrentQueue<(Guid GcId, long Seq)> _order = new();

    /// <summary>The depth of the line that woke the turn: 0 when the origin has no GC line, or the line is not a recorded agent mention.</summary>
    /// <param name="origin">The wake that started the turn.</param>
    /// <param name="gcId">The GC being posted in; a line in another GC does not count.</param>
    public int DepthOf(AgentPostOrigin origin, Guid gcId)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return origin.TriggerGcId == gcId && origin.TriggerGcSeq is { } seq && _depths.TryGetValue((gcId, seq), out var depth) ? depth : 0;
    }

    /// <summary>Records the depth of a post.</summary>
    public void Record(Guid gcId, long seq, int depth)
    {
        if (!_depths.TryAdd((gcId, seq), depth))
            return;
        _order.Enqueue((gcId, seq));
        while (_depths.Count > Capacity && _order.TryDequeue(out var oldest))
            _depths.TryRemove(oldest, out _);
    }
}
