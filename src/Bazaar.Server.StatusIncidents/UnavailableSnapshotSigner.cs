using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// The default signer: none is bound, so it refuses (doc 77 sections 7.6 and 14, fail closed). While <c>statusincidents.sign.enabled</c>
/// is on, a publish through this signer fails; the operator either binds the Identity Service signer or turns signing off.
/// </summary>
public sealed class UnavailableSnapshotSigner : ISnapshotSigner
{
    public ValueTask<SnapshotSignature> SignAsync(ReadOnlyMemory<byte> canonicalJson, CancellationToken ct) =>
        throw new SigningUnavailableException("No snapshot signer is bound; publishing is refused while signing is on.");

    public ValueTask<ReadOnlyMemory<byte>> PublicKeyDocumentAsync(CancellationToken ct) =>
        throw new SigningUnavailableException("No snapshot signer is bound.");
}
