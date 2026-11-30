using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>
/// Puts a nonce where the guest agent reads it (doc 16 "Guest nonce"): a file the agent reads once with <c>--nonce-file</c> and deletes. One
/// per VM backend, registered by the backend's own module (Hyper-V and KVM have different ways in). A backend with no delivery gets no guest
/// link: no nonce is issued for its VMs and no channel opens (fail closed).
/// </summary>
public interface IGuestNonceDelivery
{
    /// <summary>The VM backend key this delivery serves (<c>hyperv</c>, <c>kvm</c>).</summary>
    string BackendKey { get; }

    /// <summary>
    /// Writes <paramref name="nonce"/> into the running guest. The file must be readable by the guest agent's account only, and the nonce must
    /// not appear on any host command line, in a log, or in an exception message. Throws when the nonce could not be delivered.
    /// </summary>
    Task DeliverAsync(VmStartContext vm, string nonce, CancellationToken ct);
}
