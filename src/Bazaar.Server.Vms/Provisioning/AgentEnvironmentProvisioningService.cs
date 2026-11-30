using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>
/// Gives an agent its Windows and Linux VM (doc 16). For each OS with no live VM it takes the newest Ready golden image, builds an
/// Absent row sized from the <c>vm.windows.*</c> or <c>vm.linux.*</c> settings and creates it through <see cref="VmLifecycleService"/>,
/// so the row ends Stopped. Both VMs are headless unless <c>vm.headed_vm</c> names one; the flag is passed to the backend in
/// <see cref="VmSpec.Headed"/> but is not stored, and no backend acts on it yet. An OS that cannot be provisioned is reported in the
/// result and the other OS is still tried. A row left Absent by a failed create does not count as a live VM, so a later call retries and reuses that row (the database allows one live row per agent and OS).
/// </summary>
public sealed class AgentEnvironmentProvisioningService(
    IEnvironmentVmReader vms,
    IGoldenImageLookup images,
    VmLifecycleService lifecycle,
    IVmProvisioningSettings settings,
    TimeProvider clock) : IAgentEnvironmentProvisioner
{
    private static readonly VmOs[] _pair = [VmOs.Windows, VmOs.Linux];

    /// <inheritdoc />
    public async Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct)
    {
        var existing = await vms.ListVmsForAgentAsync(agentId, ct).ConfigureAwait(false);
        var headed = await settings.GetHeadedVmAsync(ct).ConfigureAwait(false);
        var failures = new List<VmProvisionFailure>();

        foreach (var os in _pair)
        {
            if (existing.Any(v => v.Os == os && v.State is not (VmState.Retired or VmState.Absent)))
                continue;

            var guestOs = AgentVmMapping.ToGuestOs(os);
            var image = await images.GetNewestReadyGoldenImageAsync(os, ct).ConfigureAwait(false);
            if (image is null)
            {
                failures.Add(new VmProvisionFailure(guestOs, VmProvisionFailureReason.NoGoldenImage, $"No Ready {os} golden image exists."));
                continue;
            }

            var size = await settings.GetSizingAsync(os, ct).ConfigureAwait(false);
            var now = clock.GetUtcNow();
            // A stale Absent row (an earlier create failed) holds the slot in the database, so its id is reused.
            var stale = existing.FirstOrDefault(v => v.Os == os && v.State == VmState.Absent);
            var row = new EnvironmentVmRecord(
                stale?.Id ?? Guid.CreateVersion7(), agentId, os, image.Id, null, VmState.Absent, size.Vcpu, size.MemoryMb, size.DiskCapGb, now, now, image.Backend);
            var isHeaded = (headed == HeadedVm.Windows && os == VmOs.Windows) || (headed == HeadedVm.Linux && os == VmOs.Linux);

            try
            {
                var result = await lifecycle.CreateAsync(row, isHeaded, ct).ConfigureAwait(false);
                if (result is VmOperationResult.Refused refused)
                    failures.Add(new VmProvisionFailure(guestOs, VmProvisionFailureReason.Refused, $"Creating the {os} VM was refused: {refused.Refusal.Reason}."));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(new VmProvisionFailure(guestOs, VmProvisionFailureReason.BackendFailed, $"Creating the {os} VM failed: {ex.GetType().Name}: {ex.Message}"));
            }
        }

        var after = await vms.ListVmsForAgentAsync(agentId, ct).ConfigureAwait(false);
        var infos = after.Where(r => r.State != VmState.Absent).Select(r => AgentVmMapping.ToInfo(r)).OfType<AgentVmInfo>().ToList();
        return new AgentEnvironmentProvisioningResult(infos, failures);
    }
}
