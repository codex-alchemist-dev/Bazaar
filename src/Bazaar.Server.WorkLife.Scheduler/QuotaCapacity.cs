using System.Threading.Channels;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Pipeline;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// The queue between the gateway's quota facts and the Resting service. The gateway calls its sink on the model-call path, so the
/// sink only enqueues and never blocks. The queue is bounded by distinct agents: a newer fact for an agent that is still waiting
/// replaces the older one (only the latest fact per agent matters, doc 09 "Quota signals"), and once <see cref="MaxAgents"/> agents are
/// waiting a fact for a further agent is dropped and counted.
/// </summary>
public sealed class CapacityFeed
{
    /// <summary>Default for <see cref="MaxAgents"/>.</summary>
    public const int DefaultMaxAgents = 4096;

    private readonly Channel<string> _ids;
    private readonly Dictionary<string, AgentCapacityChanged> _latest = [];
    private readonly Lock _gate = new();
    private long _coalesced;
    private long _dropped;

    /// <summary>Creates a feed that holds facts for at most <paramref name="maxAgents"/> agents at once.</summary>
    public CapacityFeed(int maxAgents = DefaultMaxAgents)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAgents, 1);
        MaxAgents = maxAgents;
        _ids = Channel.CreateBounded<string>(new BoundedChannelOptions(maxAgents)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite,
        });
        Reader = new LatestReader(this);
    }

    /// <summary>The most agents whose facts can wait at once.</summary>
    public int MaxAgents { get; }

    /// <summary>Reads queued capacity facts, one per agent, oldest agent first.</summary>
    public ChannelReader<AgentCapacityChanged> Reader { get; }

    /// <summary>Gauge: agents with a fact waiting.</summary>
    public int Backlog
    {
        get
        {
            lock (_gate)
                return _latest.Count;
        }
    }

    /// <summary>Counter: facts replaced by a newer fact for the same agent.</summary>
    public long Coalesced => Interlocked.Read(ref _coalesced);

    /// <summary>Counter: facts dropped because <see cref="MaxAgents"/> agents were already waiting.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Queues one fact. Never blocks.</summary>
    public void Enqueue(AgentCapacityChanged change)
    {
        lock (_gate)
        {
            if (_latest.ContainsKey(change.AgentId))
            {
                _latest[change.AgentId] = change;
                Interlocked.Increment(ref _coalesced);
                return;
            }

            if (_latest.Count >= MaxAgents)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }

            _latest[change.AgentId] = change;
            _ids.Writer.TryWrite(change.AgentId);
        }
    }

    private bool TryTake(out AgentCapacityChanged change)
    {
        change = null!;
        if (!_ids.Reader.TryRead(out var id))
            return false;
        lock (_gate)
        {
            if (!_latest.Remove(id, out var latest))
                return false;
            change = latest;
            return true;
        }
    }

    private sealed class LatestReader(CapacityFeed feed) : ChannelReader<AgentCapacityChanged>
    {
        public override Task Completion => feed._ids.Reader.Completion;

        public override bool TryRead(out AgentCapacityChanged item) => feed.TryTake(out item);

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            feed._ids.Reader.WaitToReadAsync(cancellationToken);
    }
}

/// <summary>
/// The Work-Life Simulation's gateway quota sink (docs/design/09, "Quota consumer"). The gateway reports facts only; this sink hands
/// the per-agent ones, "every allowed candidate is blocked" and "capacity is back", to the Resting service.
/// </summary>
public sealed class QuotaCapacityGatewayEventSink(CapacityFeed queue) : IGatewayEventSink
{
    /// <inheritdoc />
    public void Publish(GatewayQuotaEvent e)
    {
        if (e is AgentCapacityChanged change)
        {
            queue.Enqueue(change);
        }
    }
}
