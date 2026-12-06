namespace Bazaar.Conduit;

/// <summary>
/// How reachable the server currently is, derived from the offers Conduit publishes (doc 77 section 10, doc 39). It is never a setting,
/// so it cannot be forgotten: <see cref="Public"/> when any live offer is reachable by anyone who knows the address, otherwise
/// <see cref="Private"/>. Whether a direct peer path counts as public is OPEN (doc 77 question 5) and is not decided here.
/// </summary>
/// <remarks>Ordered so a larger value is more exposed; a floor that depends on exposure may rise with the value and never fall below the base floor.</remarks>
public enum ExposureLevel
{
    /// <summary>Only loopback, the LAN or an overlay network: reachability is limited to a known network.</summary>
    Private = 0,

    /// <summary>A public address, a relay or an onion service is live: anyone who knows the address can reach the sign-in.</summary>
    Public = 1,
}

/// <summary>Carries the new level when <see cref="IExposureState.Changed"/> is raised.</summary>
public sealed class ExposureChangedEventArgs(ExposureLevel previous, ExposureLevel current) : EventArgs
{
    public ExposureLevel Previous { get; } = previous;

    public ExposureLevel Current { get; } = current;
}

/// <summary>
/// The exposure of the server for modules that raise a sign-in or step-up floor while it is public (doc 32 owns the floor values).
/// Conduit grants no identity: reachability is not identity (doc 39 section 3), so this carries no principal.
/// </summary>
public interface IExposureState
{
    /// <summary>The level now.</summary>
    ExposureLevel Current { get; }

    /// <summary>Raised when <see cref="Current"/> changes, never when a recomputation gives the same level.</summary>
    event EventHandler<ExposureChangedEventArgs>? Changed;
}
