using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// The consolidation jobs waiting to run (docs/design/08-memory-system.md section 7.1 item 4): a bounded channel of agent ids with at most one
/// pending job per agent, so a rest that repeats while a run is queued adds nothing. The producer never waits.
/// </summary>
public sealed class MemoryLoopJobs
{
    /// <summary>Most jobs waiting at once.</summary>
    public const int Capacity = 256;

    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(Capacity)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    private readonly ConcurrentDictionary<Guid, byte> _pending = new();

    /// <summary>Queues the agent. False when one is already queued or the queue is full.</summary>
    public bool TryEnqueue(Guid agentId)
    {
        if (!_pending.TryAdd(agentId, 0))
        {
            return false;
        }

        if (_channel.Writer.TryWrite(agentId))
        {
            return true;
        }

        _pending.TryRemove(agentId, out _);
        return false;
    }

    /// <summary>Takes the next agent, waiting for one. The agent may be queued again from this point on.</summary>
    public async ValueTask<Guid> DequeueAsync(CancellationToken ct)
    {
        var agentId = await _channel.Reader.ReadAsync(ct).ConfigureAwait(false);
        _pending.TryRemove(agentId, out _);
        return agentId;
    }
}
