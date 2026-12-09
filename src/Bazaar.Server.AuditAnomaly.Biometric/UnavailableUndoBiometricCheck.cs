using Bazaar.Degradation;

namespace Bazaar.Server.AuditAnomaly.Biometric;

/// <summary>The undo check for a host without the biometric module or an assertion source. It never passes (fail closed).</summary>
public sealed class UnavailableUndoBiometricCheck(DegradedPart part) : IBiometricCheck
{
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    public Task<bool> VerifyAsync(string principalId, string purpose, CancellationToken ct) => Task.FromResult(false);
}
