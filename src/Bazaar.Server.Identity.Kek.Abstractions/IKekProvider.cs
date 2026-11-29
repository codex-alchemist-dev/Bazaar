namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The one KEK contract (doc 40, DECISIONS-LOG round 41): wraps and unwraps data-encryption keys (DEKs) under the host
/// key-encryption key (doc 14, envelope encryption). It is key-id aware. <see cref="KekId"/> names the KEK that new wraps use and is
/// stored beside each wrap, so an old wrap is refused by any provider that does not hold its KEK id. Implementations are OS-specific
/// (DPAPI on Windows, systemd credentials or TPM on Linux, OpenBao, a protected key file) and live behind this interface. The
/// associated data binds a wrapped DEK to its row, so a wrapped key cannot be moved to another row and still unwrap. The secret store
/// (<c>Bazaar.Secrets</c>) and the sealed-storage modules use this same contract.
/// </summary>
public interface IKekProvider
{
    /// <summary>Stable id of the KEK that new wraps use. Stored beside each wrapped key so rotation can find old wraps.</summary>
    string KekId { get; }

    /// <summary>Wraps a DEK under <see cref="KekId"/>. Each call returns different bytes for the same input.</summary>
    ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> dek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken);

    /// <summary>
    /// Unwraps a DEK that was wrapped under the KEK named <paramref name="keyId"/>. Throws <see cref="KekUnwrapException"/> when the
    /// KEK id is not one this provider holds, or when the wrap, the KEK or the associated data does not match.
    /// </summary>
    ValueTask<byte[]> UnwrapAsync(string keyId, ReadOnlyMemory<byte> wrappedDek, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken);
}
