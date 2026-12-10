using Bazaar.Server.VmEnvironment.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmTransport;
using Bazaar.Server.Vms.Abstractions;
using AgentVmInfo = Bazaar.Server.Vms.Abstractions.AgentVmInfo;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// The convergence pass (docs/design/16 "Environment convergence"). Per VM of the agent: a Stopped or Saved VM is started (when
/// <see cref="VmEnvironmentOptions.StartOnHire"/>); a Running VM whose guest channel is registered and that has no attached workspace
/// mount gets the agent's one host work share mounted read-write at the guest layout's workspace path. Both VMs of the pair mount the
/// same host folder (the workspace share is shared by design, doc 16 "Scoped mounts"). The Soul mount is not touched here: it is the
/// browser module's and has one writer.
/// </summary>
public sealed class AgentEnvironmentConverger(
    IAgentVmDirectory directory,
    IVmStarter starter,
    IGuestChannelDirectory channels,
    IScopedMountStore mountStore,
    IMountManager mounts,
    IWorkShareLayout shares,
    IGuestMountLayoutProvider layouts,
    VmEnvironmentOptions options) : IAgentEnvironmentConverger
{
    /// <inheritdoc />
    public async Task<EnvironmentConvergence> ConvergeAsync(Guid agentId, EnvironmentScope scope, CancellationToken ct)
    {
        var steps = new List<EnvironmentStep>();
        var vms = await directory.ListForAgentAsync(agentId, ct).ConfigureAwait(false);
        foreach (var vm in vms)
        {
            try
            {
                steps.Add(await ConvergeOneAsync(vm, scope, ct).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                steps.Add(new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.Failed, ex.GetType().Name));
            }
        }

        return new EnvironmentConvergence(agentId, steps);
    }

    private async Task<EnvironmentStep> ConvergeOneAsync(AgentVmInfo vm, EnvironmentScope scope, CancellationToken ct)
    {
        switch (vm.State)
        {
            case VmRunState.Stopped or VmRunState.Saved when options.StartOnHire && scope == EnvironmentScope.StartAndMount:
                var started = await starter.StartAsync(vm.VmId, ct).ConfigureAwait(false);
                return started.IsApplied
                    ? new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.Started, "Started.")
                    : new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.StartRefused, $"Start refused: {started.Outcome}.");
            case VmRunState.Running when options.MountWorkspace:
                return await MountWorkspaceAsync(vm, ct).ConfigureAwait(false);
            default:
                return new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.Unchanged, $"State {vm.State}; nothing to do.");
        }
    }

    private async Task<EnvironmentStep> MountWorkspaceAsync(AgentVmInfo vm, CancellationToken ct)
    {
        var attached = await mountStore.ListAttachedForAgentAsync(vm.AgentId, ct).ConfigureAwait(false);
        if (attached.Any(r => r.VmId == vm.VmId && r.Kind == MountKind.Workspace))
            return new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.Unchanged, "Workspace already mounted.");

        // The guest has said Hello only once its channel is registered; a mount before that would fail on the guest call.
        if (await channels.TryGetByVmAsync(vm.VmId, ct).ConfigureAwait(false) is null)
            return new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.WaitingForGuest, "The guest has not connected yet.");

        var os = vm.Os == VmGuestOs.Windows ? VmMounts.Abstractions.GuestOs.Windows : VmMounts.Abstractions.GuestOs.Linux;
        var hostPath = shares.WorkShareRoot(vm.AgentId);
        Directory.CreateDirectory(hostPath);
        try
        {
            await mounts.AttachAsync(
                new MountSpec(vm.AgentId, vm.VmId, os, MountKind.Workspace, MountMode.Rw, hostPath, layouts.GetLayout(os).WorkspacePath), ct)
                .ConfigureAwait(false);
            return new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.WorkspaceMounted, "Workspace mounted.");
        }
        catch (MountRefusedException ex)
        {
            return new EnvironmentStep(vm.VmId, vm.Os, EnvironmentStepOutcome.MountRefused, $"Mount refused: {ex.Reason}.");
        }
    }
}
