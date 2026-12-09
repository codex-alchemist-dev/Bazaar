namespace Bazaar.Server.Rollout;

/// <summary>The answer to "may this install be offered this build now?". <see cref="Reason"/> is one of <see cref="OfferReasons"/>.</summary>
/// <param name="Offered">True when the update may be offered.</param>
/// <param name="Reason">The fixed reason word.</param>
public sealed record OfferDecision(bool Offered, string Reason);

/// <summary>Fixed reason words of an <see cref="OfferDecision"/>.</summary>
public static class OfferReasons
{
    /// <summary>The build is rolling and the install is in its ring (or on the canary or early list).</summary>
    public const string InRing = "in_ring";

    /// <summary>The build is complete: every install on the channel may be offered it.</summary>
    public const string Complete = "complete";

    /// <summary>No release record exists for the build and the operator allows unmanaged builds (the default).</summary>
    public const string Unmanaged = "unmanaged";

    /// <summary>No release record exists and the operator requires one.</summary>
    public const string RecordRequired = "record_required";

    /// <summary>The build is halted. No new offers (doc 49 section 6).</summary>
    public const string Halted = "halted";

    /// <summary>The build is proposed but not rolling.</summary>
    public const string NotRolling = "not_rolling";

    /// <summary>The install is outside the build's current ring.</summary>
    public const string NotInRing = "not_in_ring";

    /// <summary>The store could not be read. Fails closed.</summary>
    public const string StoreUnavailable = "store_unavailable";
}

/// <summary>
/// The update feed asks this before it offers a build (doc 49 sections 6 and 7). A halted build is never offered, a rolling one only to
/// installs inside its current ring, and a read failure refuses the offer.
/// </summary>
public interface IRolloutOfferFilter
{
    /// <summary>Decides whether the install on <paramref name="channel"/> may be offered <paramref name="version"/> now.</summary>
    ValueTask<OfferDecision> DecideAsync(string installId, string channel, string version, CancellationToken cancellationToken);
}
