using System.Threading.Channels;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Pipeline;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// The queue between the gateway's quota facts and the Resting service. The gateway calls its sink on the model-call path, so the
/// sink only enqueues; the service applies each fact in order.
/// </summary>
public sealed class CapacityFeed
{
    private readonly Channel<AgentCapacityChanged> _channel = Channel.CreateUnbounded<AgentCapacityChanged>(
        new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Reads queued capacity facts in the order the gateway published them.</summary>
    public ChannelReader<AgentCapacityChanged> Reader => _channel.Reader;

    /// <summary>Queues one fact. Never blocks.</summary>
    public void Enqueue(AgentCapacityChanged change) => _channel.Writer.TryWrite(change);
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
