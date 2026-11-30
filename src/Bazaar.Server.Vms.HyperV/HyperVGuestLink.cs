using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.HyperV;

/// <summary>The Hyper-V backend's nonce delivery as the <see cref="IGuestNonceDelivery"/> the guest link looks up by backend key.</summary>
internal sealed class HyperVNonceDeliveryAdapter(HyperVGuestNonceDelivery delivery) : IGuestNonceDelivery
{
    public string BackendKey => VmBackendKeys.HyperV;

    public Task DeliverAsync(VmStartContext vm, string nonce, CancellationToken ct) =>
        delivery.DeliverAsync(vm.BackendRef, vm.Os == VmGuestOs.Windows ? VmOs.Windows : VmOs.Linux, nonce, ct);
}
