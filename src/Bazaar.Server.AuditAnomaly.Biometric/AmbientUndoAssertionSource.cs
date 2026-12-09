namespace Bazaar.Server.AuditAnomaly.Biometric;

/// <summary>
/// Holds the owner's assertion for the one undo request that is running (doc 29, Containment undo). It lives in the async flow of
/// that request and is gone when the request ends, so nothing is stored. <see cref="TakeAsync"/> hands it out once, and only for
/// the same principal and purpose it was presented for.
/// </summary>
public sealed class AmbientUndoAssertionSource : IUndoAssertionSource
{
    private sealed record Slot(string PrincipalId, string Purpose, UndoAssertion Assertion);

    private readonly AsyncLocal<Slot?> _current = new();

    /// <summary>Makes <paramref name="assertion"/> available to this request's undo. Dispose the result when the request is done.</summary>
    public IDisposable Present(string principalId, string purpose, UndoAssertion assertion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentNullException.ThrowIfNull(assertion);
        _current.Value = new Slot(principalId, purpose, assertion);
        return new Scope(this);
    }

    /// <inheritdoc />
    public Task<UndoAssertion?> TakeAsync(string principalId, string purpose, CancellationToken ct)
    {
        var slot = _current.Value;
        if (slot is null || !string.Equals(slot.PrincipalId, principalId, StringComparison.Ordinal) || !string.Equals(slot.Purpose, purpose, StringComparison.Ordinal))
            return Task.FromResult<UndoAssertion?>(null);

        _current.Value = null;
        return Task.FromResult<UndoAssertion?>(slot.Assertion);
    }

    private sealed class Scope(AmbientUndoAssertionSource owner) : IDisposable
    {
        public void Dispose() => owner._current.Value = null;
    }
}
