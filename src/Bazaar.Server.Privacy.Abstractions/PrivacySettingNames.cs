namespace Bazaar.Server.Privacy;

/// <summary>
/// Names and allowed values of the privacy-law compliance settings (docs/design/32-remote-access-auth-and-privacy.md, Settings table).
/// The mechanism is PROPOSED in doc 32 section 9; the two keys and their defaults are the doc's table. Pure constants.
/// </summary>
public static class PrivacySettingNames
{
    /// <summary>Setting <c>privacy.profile</c>.</summary>
    public const string Profile = "privacy.profile";

    /// <summary>Setting <c>privacy.overlays</c>.</summary>
    public const string Overlays = "privacy.overlays";

    /// <summary>The one-person profile. The shipped default.</summary>
    public const string ProfilePersonal = "personal";

    /// <summary>The stricter profile for an instance with several human members.</summary>
    public const string ProfileCompanyGlobal = "company-global";

    /// <summary>EU and UK overlay. Its content needs counsel (doc 32 section 9).</summary>
    public const string OverlayEuUk = "eu-uk";

    /// <summary>California overlay. Its content needs counsel.</summary>
    public const string OverlayCalifornia = "california";

    /// <summary>Philippines overlay. Its content needs counsel.</summary>
    public const string OverlayPhilippines = "philippines";

    /// <summary>Every profile value, in declaration order.</summary>
    public static IReadOnlyList<string> Profiles { get; } = [ProfilePersonal, ProfileCompanyGlobal];

    /// <summary>Every overlay value, in declaration order. This is also the shipped default of <see cref="Overlays"/> (doc 32: "all three").</summary>
    public static IReadOnlyList<string> AllOverlays { get; } = [OverlayEuUk, OverlayCalifornia, OverlayPhilippines];
}
