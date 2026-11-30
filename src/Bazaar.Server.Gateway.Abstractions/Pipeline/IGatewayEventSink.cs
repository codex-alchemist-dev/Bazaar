using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Gateway.Pipeline;

/// <summary>
/// Receives the quota facts the gateway reports. The gateway reports facts only. Several sinks may be registered; the host hands
/// each fact to every one. The Work-Life Simulation's sink (docs/design/09, "Quota consumer") turns them into Resting.
/// </summary>
public interface IGatewayEventSink
{
    /// <summary>Handles one fact. Must not block and must not throw; the gateway does not wait for it.</summary>
    void Publish(GatewayQuotaEvent e);
}
