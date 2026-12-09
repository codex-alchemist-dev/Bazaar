using Bazaar.Approvals;
using Bazaar.Server.Biometric;

namespace Bazaar.Server.AuditAnomaly.Biometric;

/// <summary>An assertion the owner's device produced, with the owner payload it covers (doc 48 section 8.1, "Binding to the action").</summary>
public sealed record UndoAssertion(BiometricAssertion Assertion, OwnerPayload Payload);

/// <summary>
/// Supplies the owner's device assertion for one containment undo. The device signs the challenge derived from the payload of
/// the undo action, so the assertion cannot be replayed for another action. Returns null when the owner has presented none.
/// The approval surface that collects it (doc 29) is a separate module; this port is the seam.
/// </summary>
public interface IUndoAssertionSource
{
    Task<UndoAssertion?> TakeAsync(string principalId, string purpose, CancellationToken ct);
}
