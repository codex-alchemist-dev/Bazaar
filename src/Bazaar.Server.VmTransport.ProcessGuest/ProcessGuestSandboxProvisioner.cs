using Bazaar.Server.Vms.Abstractions;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// Wraps the VM module's sandbox port on a host with no VM backend (doc 16 "Sandbox rows for the process guest"). When the inner provisioner fails
/// with <see cref="VmProvisionFailureReason.NoBackend"/> for Linux, the sandbox id's Linux row is recorded through <see cref="IGuestVmRegistrar"/> and the
/// guest host starts a process guest for it. A Windows request keeps failing, and a host with a backend never reaches the registrar. Retiring such a VM
/// retires its row, which stops the guest, and then deletes the sandbox's work share directory.
/// </summary>
public sealed class ProcessGuestSandboxProvisioner(
    ISandboxVmProvisioner inner,
    IGuestVmRegistrar registrar,
    IAgentVmDirectory? directory,
    HostWorkShareLayout shares) : ISandboxVmProvisioner
{
    /// <inheritdoc />
    public async Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await inner.ProvisionAsync(request, ct).ConfigureAwait(false);
        if (result.Vm is not null || result.Failure is not { Os: VmGuestOs.Linux, Reason: VmProvisionFailureReason.NoBackend })
            return result;

        var vm = await registrar.EnsureRunningLinuxVmAsync(request.SandboxId, ProcessGuestProvisioner.GuestName(request.SandboxId), ct).ConfigureAwait(false);
        return SandboxVmResult.Success(new SandboxVmInfo(vm.VmId, request.SandboxId, VmGuestOs.Linux));
    }

    /// <inheritdoc />
    public async Task RetireAsync(Guid vmId, CancellationToken ct)
    {
        // A row this provider recorded is found by its reference; anything else belongs to the real backend.
        var row = directory is null
            ? null
            : (await directory.ListRunningAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(v => v.VmId == vmId && v.BackendRef is { } r && r.StartsWith(ProcessGuestNames.Prefix, StringComparison.Ordinal));
        if (row is null)
        {
            await inner.RetireAsync(vmId, ct).ConfigureAwait(false);
            return;
        }

        await registrar.RetireAsync(vmId, ct).ConfigureAwait(false);
        DeleteShare(row.AgentId);
    }

    private void DeleteShare(Guid sandboxId)
    {
        var id = sandboxId.ToString("D");
        var path = Path.GetFullPath(shares.GetWorktreeRoot(id));
        // Only a directory that is named for this sandbox id, never a shared root.
        if (path.Length < 8 || !path.Contains(id, StringComparison.Ordinal) || !Directory.Exists(path))
            return;
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // The guest may still hold a handle for a moment; the directory is private to this sandbox id, so a leftover is harmless and not reused.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
