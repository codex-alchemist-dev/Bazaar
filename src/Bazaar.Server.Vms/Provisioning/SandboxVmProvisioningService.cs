using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>
/// The sandbox VM port (docs/design/16, "Sandbox VM port"; PROPOSED). A sandbox id is stored where an agent id goes, so the one-live-VM
/// index, the guest channel directory, the start guards and the egress policy apply unchanged, and a principal with no allowlist is denied
/// egress. The service has no mount call and passes no secret. A VM is Running only when the lifecycle service applied the start (every
/// start guard, the egress guard included, said yes); otherwise the row is retired.
/// </summary>
public sealed class SandboxVmProvisioningService(
    IEnvironmentVmReader vms,
    IGoldenImageLookup images,
    VmLifecycleService lifecycle,
    IVmProvisioningSettings settings,
    TimeProvider clock) : ISandboxVmProvisioner
{
    /// <inheritdoc />
    public async Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var os = request.Os == VmGuestOs.Windows ? VmOs.Windows : VmOs.Linux;

        var existing = await vms.ListVmsForAgentAsync(request.SandboxId, ct).ConfigureAwait(false);
        if (existing.FirstOrDefault(v => v.Os == os && v.State == VmState.Running && v.BackendRef is not null) is { } running)
            return SandboxVmResult.Success(new SandboxVmInfo(running.Id, request.SandboxId, request.Os));

        var image = await images.GetNewestReadyGoldenImageAsync(os, ct).ConfigureAwait(false);
        if (image is null)
            return Fail(request.Os, VmProvisionFailureReason.NoGoldenImage, $"No Ready {os} golden image exists.");

        var size = await settings.GetSizingAsync(os, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        // A stale row left Absent by an earlier failed create holds the slot (unique index), so its id is reused. A live row that is not
        // Running (for example Stopped after a crash) is started instead of creating a second one.
        var live = existing.FirstOrDefault(v => v.Os == os && v.State is not (VmState.Retired or VmState.Absent));
        var stale = existing.FirstOrDefault(v => v.Os == os && v.State == VmState.Absent);
        var vmId = live?.Id ?? stale?.Id ?? Guid.CreateVersion7();

        if (live is null)
        {
            var row = new EnvironmentVmRecord(vmId, request.SandboxId, os, image.Id, null, VmState.Absent, size.Vcpu, size.MemoryMb, size.DiskCapGb, now, now, image.Backend);
            try
            {
                var created = await lifecycle.CreateAsync(row, headed: false, ct).ConfigureAwait(false);
                if (created is VmOperationResult.Refused refused)
                    return Fail(request.Os, VmProvisionFailureReason.Refused, $"Creating the sandbox VM was refused: {refused.Refusal.Reason}.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Fail(request.Os, VmProvisionFailureReason.BackendFailed, $"Creating the sandbox VM failed: {ex.GetType().Name}.");
            }
        }

        VmOperationResult started;
        try
        {
            started = await lifecycle.StartAsync(vmId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RetireQuietlyAsync(vmId).ConfigureAwait(false);
            return Fail(request.Os, VmProvisionFailureReason.BackendFailed, $"Starting the sandbox VM failed: {ex.GetType().Name}.");
        }

        if (started is VmOperationResult.Refused refusedStart)
        {
            await RetireQuietlyAsync(vmId).ConfigureAwait(false);
            return Fail(request.Os, VmProvisionFailureReason.Refused, $"Starting the sandbox VM was refused: {refusedStart.Refusal.Reason}.");
        }

        return SandboxVmResult.Success(new SandboxVmInfo(vmId, request.SandboxId, request.Os));
    }

    /// <inheritdoc />
    public async Task RetireAsync(Guid vmId, CancellationToken ct)
    {
        var state = await lifecycle.GetStateAsync(vmId, ct).ConfigureAwait(false);
        if (state is null or VmState.Retired)
            return;
        if (state is VmState.Running or VmState.Restored)
        {
            await lifecycle.StopAsync(vmId, StopMode.Force, ct).ConfigureAwait(false);
        }

        await lifecycle.RetireAsync(vmId, ct).ConfigureAwait(false);
    }

    // A cleanup after a failed start must not hide the failure that caused it, and must run even when the caller cancelled.
    private async Task RetireQuietlyAsync(Guid vmId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await RetireAsync(vmId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The row stays Stopped and visible in the VM list (doc 16 "Sandbox VM port", failure).
        }
    }

    private static SandboxVmResult Fail(VmGuestOs os, VmProvisionFailureReason reason, string message) =>
        SandboxVmResult.Fail(new VmProvisionFailure(os, reason, message));
}
