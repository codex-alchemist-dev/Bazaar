using System.Text;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.VmTransport;

/// <summary>
/// One running VM the channel opener should open a guest channel to (doc 16 "Channel opener", PROPOSED).
/// </summary>
/// <param name="VmId">The environment VM id (<c>environment_vm.id</c>). The guest echoes it in its Hello.</param>
/// <param name="AgentId">The owning agent, a non-empty GUID in any format.</param>
/// <param name="BackendRef">The VM's backend ref name: what the transport reports as the peer id, and the name the registry checks.</param>
/// <param name="Os">The guest OS.</param>
/// <param name="Nonce">The server-issued secret the guest must echo in its Hello. Never log it, put it in an exception or in an audit record. Empty when <paramref name="Verifier"/> is set: a ledger that stores only a hash has no plaintext to give.</param>
/// <param name="Verifier">Checks and consumes the nonce the guest presents (doc 16 "Guest nonce"). When set, <paramref name="Nonce"/> is not used.</param>
/// <param name="Openable">
/// False when no attempt should be started for this VM now (the ledger holds no live nonce, because the last one was used by the channel that is
/// open). The VM is still listed, so the opener keeps its channel: a VM that leaves the list has its channel released.
/// </param>
/// <param name="Backend">The VM backend key (<c>hyperv</c>, <c>kvm</c>, <c>windows-sandbox</c>) that holds the VM. It picks the per-backend peer id resolver.</param>
public sealed record GuestOpenTarget(
    Guid VmId,
    string AgentId,
    string BackendRef,
    GuestOs Os,
    string Nonce,
    IGuestNonceVerifier? Verifier = null,
    string? Backend = null,
    bool Openable = true)
{
    // The generated record printer would write every member, the nonce included. Leave it out, so a logged target cannot leak it.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("VmId = ").Append(VmId).Append(", Os = ").Append(Os);
        return true;
    }
}

/// <summary>
/// The running VMs a guest channel should be opened to. The host implements it over the VM store; the opener never reads the store itself.
/// A VM that is not in the list is not opened to, so a host that cannot say which VMs run (or has no nonce for one) lists none.
/// </summary>
public interface IGuestOpenTargets
{
    /// <summary>Every VM that is running now and has a nonce. A VM that is not running is absent.</summary>
    ValueTask<IReadOnlyList<GuestOpenTarget>> ListRunningAsync(CancellationToken ct);

    /// <summary>One VM, or null when it is not running (or unknown, or has no nonce).</summary>
    ValueTask<GuestOpenTarget?> GetAsync(Guid vmId, CancellationToken ct);
}

/// <summary>
/// Checks the nonce a guest presents in its Hello against what the server issued, and uses it up. The server keeps only a hash of the nonce, so
/// it cannot hand the plaintext to the channel: the channel asks the verifier instead (doc 16 "Guest nonce", PROPOSED).
/// </summary>
public interface IGuestNonceVerifier
{
    /// <summary>
    /// True when <paramref name="presented"/> is the unexpired, unused nonce issued for <paramref name="vmId"/>. A true answer consumes it: the
    /// same value is refused afterwards. The answer for a wrong, expired, reused or unknown nonce is the same false, so the guest learns nothing.
    /// The value is a secret: the implementation must not log it.
    /// </summary>
    ValueTask<bool> VerifyAndConsumeAsync(Guid vmId, string presented, CancellationToken ct);
}

/// <summary>
/// Maps a running VM of one backend to the peer id its transport reports. One is registered per backend; the transport picks by
/// <see cref="GuestOpenTarget.Backend"/>. A backend with none keeps the backend ref as the peer id.
/// </summary>
public interface IBackendGuestPeerIds
{
    /// <summary>The backend key this resolver answers for.</summary>
    string BackendKey { get; }

    /// <summary>The peer id for <paramref name="target"/>, or null when the hypervisor does not know the VM yet. Never a secret.</summary>
    ValueTask<string?> ResolveAsync(GuestOpenTarget target, CancellationToken ct);
}
