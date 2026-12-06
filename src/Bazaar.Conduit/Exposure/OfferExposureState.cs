namespace Bazaar.Conduit;

/// <summary>
/// Derives the exposure level from Conduit offers (doc 77 section 10): <c>Public</c> when any live offer has scope <c>Internet</c>,
/// <c>Relay</c> or <c>Onion</c>; <c>Private</c> for <c>Loopback</c>, <c>Lan</c> and <c>Overlay</c>. <c>PeerToPeer</c> is OPEN (doc 77
/// question 5), so until the owner decides, it is treated as public, the more protective reading: a floor that rises too often costs
/// convenience, one that fails to rise costs safety.
/// </summary>
public static class ExposureDerivation
{
    /// <summary>The level for a set of offers. An expired offer is not live. No offers means private.</summary>
    public static ExposureLevel FromOffers(IEnumerable<ConduitOffer> offers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(offers);
        return offers.Any(o => (o.ExpiresAt is null || o.ExpiresAt > now) && IsPublic(o.Scope)) ? ExposureLevel.Public : ExposureLevel.Private;
    }

    /// <summary>Whether a path of this scope can be reached by anyone who knows the address.</summary>
    public static bool IsPublic(ConduitScope scope) => scope is ConduitScope.Internet or ConduitScope.Relay or ConduitScope.Onion or ConduitScope.PeerToPeer;
}

/// <summary>
/// An <see cref="IExposureState"/> over a source of current offers (for example the Conduit registry's <c>CurrentOffers</c>). The level is
/// recomputed on every read, so it is never stored or stale; <see cref="Refresh"/> raises <see cref="Changed"/> when the level moved since
/// the last refresh. The host calls it when offers change.
/// </summary>
public sealed class OfferExposureState(Func<IReadOnlyList<ConduitOffer>> offers, TimeProvider clock) : IExposureState
{
    private readonly Lock _gate = new();
    private ExposureLevel _last = ExposureLevel.Private;

    public event EventHandler<ExposureChangedEventArgs>? Changed;

    public ExposureLevel Current => ExposureDerivation.FromOffers(offers(), clock.GetUtcNow());

    /// <summary>Recomputes the level and raises <see cref="Changed"/> if it differs from the last one seen. Returns the level.</summary>
    public ExposureLevel Refresh()
    {
        var now = Current;
        ExposureLevel previous;
        lock (_gate)
        {
            previous = _last;
            _last = now;
        }

        if (previous != now)
        {
            Changed?.Invoke(this, new ExposureChangedEventArgs(previous, now));
        }

        return now;
    }
}
