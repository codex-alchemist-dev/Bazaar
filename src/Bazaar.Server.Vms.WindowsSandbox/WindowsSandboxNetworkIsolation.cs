using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>
/// A Windows Sandbox guest has no network path when its configuration says <c>Networking</c> is disabled, which is the default. Only then is the
/// guest isolated by construction, so the egress start guard has nothing to enforce. Any other mode needs a policy applied (fail closed).
/// </summary>
public sealed class WindowsSandboxNetworkIsolation(WindowsSandboxNetworking networking) : IVmNetworkIsolation
{
    public string BackendKey => VmBackendKeys.WindowsSandbox;

    public ValueTask<bool> IsIsolatedByConstructionAsync(VmStartContext vm, CancellationToken ct) =>
        ValueTask.FromResult(networking == WindowsSandboxNetworking.Disable);
}
