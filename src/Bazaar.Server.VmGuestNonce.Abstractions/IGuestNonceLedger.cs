using Bazaar.Server.VmTransport;

namespace Bazaar.Server.VmGuestNonce;

/// <summary>A freshly issued guest nonce. The plaintext exists only here: the server keeps its hash.</summary>
/// <param name="Value">The secret to deliver to the guest. Never log it, audit it, or put it in an exception.</param>
/// <param name="ExpiresAt">When the nonce stops being accepted.</param>
public sealed record IssuedGuestNonce(string Value, DateTimeOffset ExpiresAt)
{
    // The generated printer would write the value. Leave it out, so a logged record cannot leak it.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ExpiresAt = ").Append(ExpiresAt);
        return true;
    }
}

/// <summary>
/// The guest nonce ledger (doc 16 "Guest nonce", PROPOSED): issues one random 32-byte nonce per VM start, keeps only its hash, and accepts it
/// once. It is also the <see cref="IGuestNonceVerifier"/> the guest channel asks when a Hello arrives.
/// </summary>
public interface IGuestNonceLedger : IGuestNonceVerifier
{
    /// <summary>
    /// Issues a new nonce for the VM and kills any earlier one (a VM has at most one live nonce). The value is returned once and cannot be read
    /// back.
    /// </summary>
    ValueTask<IssuedGuestNonce> IssueAsync(Guid vmId, CancellationToken ct);

    /// <summary>True when the VM has a nonce that is issued, unexpired and not used. The channel opener lists a VM as a target only then.</summary>
    ValueTask<bool> HasPendingAsync(Guid vmId, CancellationToken ct);

    /// <summary>Kills the VM's nonce (it stopped, retired, or its delivery failed). A missing nonce is not an error.</summary>
    ValueTask RevokeAsync(Guid vmId, CancellationToken ct);
}
