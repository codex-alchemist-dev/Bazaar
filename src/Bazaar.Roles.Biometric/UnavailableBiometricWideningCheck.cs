using Bazaar.Degradation;
using Bazaar.Roles.Abstractions;

namespace Bazaar.Roles.Biometric;

/// <summary>
/// <see cref="IWideningBiometricCheck"/> for a host with no biometric module. It never passes, so a grant widening is refused
/// (doc 48 section 8.1: the biometric layer is required once this module is composed). Fails closed, never open.
/// </summary>
public sealed class UnavailableBiometricWideningCheck(DegradedPart part) : IWideningBiometricCheck
{
    /// <summary>The part that is unavailable, for health and messages.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<bool> PassedAsync(GrantWideningRequest request, OwnerWideningApproval approval, CancellationToken ct = default) =>
        Task.FromResult(false);
}
