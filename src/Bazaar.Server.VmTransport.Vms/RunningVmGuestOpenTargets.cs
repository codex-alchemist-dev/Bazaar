using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.VmTransport.Vms;

/// <summary>The VM rows the open targets need. A seam over <see cref="IEnvironmentRepository"/> so the mapping is tested without a database.</summary>
public interface IRunningVmSource
{
    /// <summary>Every VM that is not retired.</summary>
    Task<IReadOnlyList<EnvironmentVmRecord>> ListNonRetiredAsync(CancellationToken ct);

    /// <summary>One VM, or null.</summary>
    Task<EnvironmentVmRecord?> GetAsync(Guid vmId, CancellationToken ct);
}

/// <summary><see cref="IRunningVmSource"/> over the Vms environment repository.</summary>
public sealed class RepositoryRunningVmSource(IEnvironmentRepository repository) : IRunningVmSource
{
    /// <inheritdoc />
    public Task<IReadOnlyList<EnvironmentVmRecord>> ListNonRetiredAsync(CancellationToken ct) => repository.ListNonRetiredVmsAsync(ct);

    /// <inheritdoc />
    public Task<EnvironmentVmRecord?> GetAsync(Guid vmId, CancellationToken ct) => repository.GetVmAsync(vmId, ct);
}

/// <summary>
/// <see cref="IGuestOpenTargets"/> over the VM store (doc 16 "Channel opener", PROPOSED). A VM is a target only when its state is
/// <see cref="VmState.Running"/>, it has a backend ref that passes the strict VM-name pattern, and the VM is listed while it runs. The target is <see cref="GuestOpenTarget.Openable"/> only while <see cref="IGuestNonceLedger"/> holds a live (issued,
/// unexpired, unused) nonce for it, so a used nonce does not release the open channel. The target carries the ledger as its verifier, because the ledger keeps only a hash: there is no plaintext to hand
/// over. Anything else is left out, so the opener never waits on a VM it could not verify.
/// </summary>
public sealed class RunningVmGuestOpenTargets(IRunningVmSource vms, IGuestNonceLedger nonces) : IGuestOpenTargets
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<GuestOpenTarget>> ListRunningAsync(CancellationToken ct)
    {
        var records = await vms.ListNonRetiredAsync(ct).ConfigureAwait(false);
        var targets = new List<GuestOpenTarget>();
        foreach (var record in records)
        {
            if (record.State == VmState.Running && await MapAsync(record, ct).ConfigureAwait(false) is { } target)
            {
                targets.Add(target);
            }
        }

        return targets;
    }

    /// <inheritdoc />
    public async ValueTask<GuestOpenTarget?> GetAsync(Guid vmId, CancellationToken ct)
    {
        var record = await vms.GetAsync(vmId, ct).ConfigureAwait(false);
        return record is { State: VmState.Running } ? await MapAsync(record, ct).ConfigureAwait(false) : null;
    }

    private async ValueTask<GuestOpenTarget?> MapAsync(EnvironmentVmRecord record, CancellationToken ct)
    {
        if (!GuestChannelRegistry.IsValidVmName(record.BackendRef))
        {
            return null;
        }

        // The guest channel serves Windows and Linux guests only; a device guest (doc 62) is never an open target.
        if (record.Os is not (VmOs.Windows or VmOs.Linux))
        {
            return null;
        }

        bool pending;
        try
        {
            pending = await nonces.HasPendingAsync(record.Id, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A ledger that cannot be read must neither hide the VM (its open channel would be released) nor start an attempt.
            pending = false;
        }

        return new GuestOpenTarget(
                record.Id,
                record.AgentId.ToString("D"),
                record.BackendRef!,
                record.Os == VmOs.Windows ? GuestOs.Windows : GuestOs.Linux,
                Nonce: string.Empty,
                Verifier: nonces,
                Backend: record.Backend,
                Openable: pending);
    }
}
