using Bazaar.Approvals;
using Bazaar.Erasure.Abstractions;

namespace Bazaar.Erasure;

/// <summary>
/// The only route to an erasure (doc 01 C01, doc 15 approvals, doc 32 section 9). Checks run in order and the first failure refuses
/// before anything is destroyed: the person id is usable; the approval is for <see cref="ErasureArgs.EraseAction"/> and this exact
/// person; it was signed by the owner who asks; the shared <see cref="IOwnerSignatureVerifier"/> accepts the signature (key, owner,
/// expiry, single-use nonce). Only then does the <see cref="ErasureCoordinator"/> run. A refusal changes nothing.
/// </summary>
public sealed class OwnerErasureService(ErasureCoordinator coordinator, IOwnerSignatureVerifier verifier, TimeProvider clock) : IOwnerErasureService
{
    /// <inheritdoc />
    public async Task<ErasureRequestOutcome> EraseAsync(Guid owner, Guid personId, OwnerErasureApproval? approval, CancellationToken ct = default)
    {
        if (owner == Guid.Empty || personId == Guid.Empty)
            return ErasureRequestOutcome.Refused(ErasureRefusal.Invalid);
        if (approval is null)
            return ErasureRequestOutcome.Refused(ErasureRefusal.NotApproved);

        var payload = approval.Payload;
        if (payload.Action != ErasureArgs.EraseAction
            || payload.HumanId != owner
            || !payload.ArgsHash.AsSpan().SequenceEqual(ErasureArgs.EraseHash(personId)))
        {
            return ErasureRequestOutcome.Refused(ErasureRefusal.NotApproved);
        }

        if (await verifier.VerifyAsync(payload, approval.Signature, clock.GetUtcNow(), ct).ConfigureAwait(false) != OwnerSignatureVerdict.Valid)
            return ErasureRequestOutcome.Refused(ErasureRefusal.SignatureRefused);

        return ErasureRequestOutcome.Ran(await coordinator.EraseAsync(personId, ct).ConfigureAwait(false));
    }
}
