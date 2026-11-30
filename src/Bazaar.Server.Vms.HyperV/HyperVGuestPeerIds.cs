using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Vms.HyperV;

/// <summary>
/// Names a Hyper-V guest to the transport. A Hyper-V socket listener reports the peer as the hypervisor's VM GUID, in the "D" format
/// (<c>HvSocketListener</c> writes <c>VmId.ToString("D")</c>), so the peer id is that string for the VM named by the backend ref.
/// </summary>
public sealed class HyperVGuestPeerIds(IHyperVHost host) : IBackendGuestPeerIds
{
    /// <inheritdoc />
    public string BackendKey => Bazaar.Server.Vms.Lifecycle.VmBackendKeys.HyperV;

    private readonly IHyperVHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>The peer id of the target's VM, or null when Hyper-V has no VM of that name.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
    /// <exception cref="ArgumentException">The backend ref is not a VM name this provider creates.</exception>
    public async ValueTask<string?> ResolveAsync(GuestOpenTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!HyperVNames.IsVmName(target.BackendRef))
        {
            throw new ArgumentException("The backend ref is not a VM name this provider creates.", nameof(target));
        }

        var id = await _host.GetVmIdAsync(target.BackendRef, ct).ConfigureAwait(false);
        return id?.ToString("D");
    }
}
