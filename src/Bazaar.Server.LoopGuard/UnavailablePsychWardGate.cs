using Bazaar.LoopGuard.Abstractions;

namespace Bazaar.Server.LoopGuard;

/// <summary>
/// The <see cref="IPsychWardGate"/> used when the host composes no Psych Ward. Admission refuses with a clear message; the trip
/// recorder logs that and still keeps the guard_event row and the GC notice, so the trip is never lost and the host still starts.
/// </summary>
public sealed class UnavailablePsychWardGate : IPsychWardGate
{
    /// <inheritdoc />
    public Task AdmitAsync(LoopTrip trip, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Psych Ward unavailable: IPsychWardGate not bound (compose the Psych Ward module with AddBazaarPsychWard); the loop-guard trip was recorded but nobody was admitted.");
}
