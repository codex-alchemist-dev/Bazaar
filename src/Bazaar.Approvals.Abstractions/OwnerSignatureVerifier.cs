namespace Bazaar.Approvals;

/// <summary>Why an owner signature was accepted or refused. Only <see cref="Valid"/> lets an action run.</summary>
public enum OwnerSignatureVerdict
{
    Valid,
    BadSignature,
    UnknownDevice,
    RevokedDevice,
    NotTheOwner,
    Expired,
    NonceReplayed,

    /// <summary>ExpiresAt is not after IssuedAt, or is further after it than the maximum lifetime.</summary>
    InvalidLifetime,

    /// <summary>IssuedAt is in the future beyond the allowed clock skew.</summary>
    IssuedInFuture,
}

/// <summary>
/// The one owner-signature check (doc 32 section 5a). Every owner-gated action goes through it: merges, module permission
/// approvals and legal holds. It fails closed, so anything that is not <see cref="OwnerSignatureVerdict.Valid"/> is refused.
/// </summary>
public interface IOwnerSignatureVerifier
{
    /// <summary>Checks the signature, the key, its owner, the expiry and the nonce. The nonce is spent only on a valid signature.</summary>
    Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// An owner-signature verifier that can check without spending the nonce, so a caller with later checks (a merge gate that still has
/// to look at the head and the checks) spends the nonce last and atomically, right before the action runs. <see cref="IOwnerSignatureVerifier.VerifyAsync"/>
/// stays check-then-spend in one call for every other caller.
/// </summary>
public interface IOwnerSignatureChecker : IOwnerSignatureVerifier
{
    /// <summary>Every check of <see cref="IOwnerSignatureVerifier.VerifyAsync"/> except spending the nonce. A replayed nonce is only caught by <see cref="TrySpendAsync"/>.</summary>
    Task<OwnerSignatureVerdict> CheckAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Spends the payload's nonce in one conditional write (insert-if-absent), so two callers with the same nonce cannot both win.
    /// False when it was already spent.
    /// </summary>
    Task<bool> TrySpendAsync(OwnerPayload payload, CancellationToken cancellationToken);
}
