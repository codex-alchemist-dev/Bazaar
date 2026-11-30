using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Maps the server's <see cref="UiProfile"/> (doc 02) onto the <see cref="PhoneProfile"/> the phone pager and its offline cache
/// use. It picks the variant for a posture locally, so a fold or unfold needs no round trip (DECISIONS-LOG C27).
/// </summary>
public static class UiProfileMapper
{
    /// <summary>The posture used when the profile has no variant for the requested one.</summary>
    public const string FallbackPosture = "compact";

    /// <summary>
    /// Returns the pane kinds of the leaves of the variant for <paramref name="posture"/>, in depth-first order. An unknown or
    /// missing posture falls back to <see cref="FallbackPosture"/>, then to the first variant; a profile with no variants maps to an
    /// empty pager.
    /// </summary>
    public static PhoneProfile ToPhoneProfile(UiProfile profile, string posture)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var variant = profile.Variants.FirstOrDefault(v => v.Posture == posture)
            ?? profile.Variants.FirstOrDefault(v => v.Posture == FallbackPosture)
            ?? (profile.Variants.Count > 0 ? profile.Variants[0] : null);
        var kinds = variant is null
            ? []
            : variant.Nodes.Where(n => n.PaneKind is not null).Select(n => n.PaneKind!).ToArray();
        return new PhoneProfile(profile.Revision, kinds);
    }
}
