using Bazaar.Approvals;

namespace Bazaar.Skills;

/// <summary>The verifier a host without the Approvals module gets: it accepts nothing, so no skill can be approved (fails closed).</summary>
internal sealed class UnavailableOwnerVerifier : IOwnerSignatureVerifier
{
    /// <inheritdoc />
    public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult(OwnerSignatureVerdict.UnknownDevice);
}
