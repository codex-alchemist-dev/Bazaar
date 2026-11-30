using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Gateway.Pipeline;

/// <summary>Drops every event. The default sink. The interface is <see cref="IGatewayEventSink"/> in Bazaar.Server.Gateway.Abstractions.</summary>
public sealed class NullGatewayEventSink : IGatewayEventSink
{
    public static NullGatewayEventSink Instance { get; } = new();

    public void Publish(GatewayQuotaEvent e)
    {
    }
}
