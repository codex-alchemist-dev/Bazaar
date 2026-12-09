using Bazaar.Server.Biometric;

namespace Bazaar.Server.AuditAnomaly.Biometric;

/// <summary>
/// <see cref="IBiometricCheck"/> backed by the shared <see cref="IBiometricAssertionVerifier"/> (doc 48 sections 5.6 and 8). Undo of
/// a live containment is a high-risk action, so the factor allow-list and the liveness floor apply. The assertion must be for
/// the requesting human. Only a <see cref="BiometricVerdict.Valid"/> verdict passes; the verifier's sign counter refuses a replay.
/// No biometric data is stored here.
/// </summary>
public sealed class OwnerBiometricUndoCheck(IUndoAssertionSource source, IBiometricAssertionVerifier verifier, TimeProvider clock) : IBiometricCheck
{
    public async Task<bool> VerifyAsync(string principalId, string purpose, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(principalId))
            return false;
        if (await source.TakeAsync(principalId, purpose, ct).ConfigureAwait(false) is not { } undo)
            return false;
        if (!Guid.TryParse(principalId, out var human) || undo.Payload.HumanId != human)
            return false;

        return await verifier.VerifyAsync(undo.Assertion, undo.Payload, highRisk: true, clock.GetUtcNow(), ct).ConfigureAwait(false) == BiometricVerdict.Valid;
    }
}
