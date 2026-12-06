using Bazaar.Degradation;

namespace Bazaar.Server.Walkthrough;

/// <summary>
/// <see cref="IWalkthroughPrefsStore"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). It remembers nothing:
/// a read or write throws <see cref="PartUnavailableException"/>, which the route turns into 503.
/// </summary>
public sealed class UnavailableWalkthroughPrefsStore(DegradedPart part) : IWalkthroughPrefsStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task<WalkthroughPrefs?> GetAsync(string personId, CancellationToken cancellationToken = default) =>
        Task.FromException<WalkthroughPrefs?>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task SetAsync(string personId, WalkthroughPrefs prefs, CancellationToken cancellationToken = default) =>
        Task.FromException(new PartUnavailableException(Part));
}
