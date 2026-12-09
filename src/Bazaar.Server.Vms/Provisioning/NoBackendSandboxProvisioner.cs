using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>The sandbox provisioner when no VM backend is configured: every request fails with a reason, nothing is created.</summary>
public sealed class NoBackendSandboxProvisioner : ISandboxVmProvisioner
{
    /// <inheritdoc />
    public Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(SandboxVmResult.Fail(new VmProvisionFailure(request.Os, VmProvisionFailureReason.NoBackend, "No VM backend is configured.")));
    }

    /// <inheritdoc />
    public Task RetireAsync(Guid vmId, CancellationToken ct) => Task.CompletedTask;
}
