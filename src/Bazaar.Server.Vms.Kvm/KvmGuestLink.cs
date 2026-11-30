using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Kvm.Virsh;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Vms.Kvm;

/// <summary>The KVM backend's side of the guest link (doc 16 "Guest nonce"): nonce delivery through the QEMU guest agent.</summary>
internal sealed class KvmNonceDeliveryAdapter(KvmGuestNonceDelivery delivery) : IGuestNonceDelivery
{
    public string BackendKey => VmBackendKeys.Kvm;

    public Task DeliverAsync(VmStartContext vm, string nonce, CancellationToken ct) =>
        delivery.DeliverAsync(vm.BackendRef, vm.Os == VmGuestOs.Windows ? VmOs.Windows : VmOs.Linux, nonce, ct);
}

/// <summary>The peer id of a KVM guest is its vsock CID, which libvirt assigns when the domain runs.</summary>
internal sealed class KvmGuestPeerIds(IKvmHost host) : IBackendGuestPeerIds
{
    public string BackendKey => VmBackendKeys.Kvm;

    public async ValueTask<string?> ResolveAsync(GuestOpenTarget target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        var cid = await host.GetVsockCidAsync(target.BackendRef, ct).ConfigureAwait(false);
        return cid?.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// KVM domains are defined with no network interface (<see cref="KvmDomainXml"/>), so a guest has no network path and there is nothing for the
/// egress enforcer to filter. The only way in or out is the vsock channel.
/// </summary>
internal sealed class KvmNetworkIsolation : IVmNetworkIsolation
{
    public string BackendKey => VmBackendKeys.Kvm;

    public ValueTask<bool> IsIsolatedByConstructionAsync(VmStartContext vm, CancellationToken ct) => ValueTask.FromResult(true);
}
