namespace Bazaar.Client.Theme.Avalonia;

/// <summary>
/// Which control styles <see cref="ThemeApplier"/> installs with the tokens (doc 93 "Desktop and phone split", doc 101 section 1).
/// Both profiles install the same token dictionary, theme variant and Fluent key mapping.
/// </summary>
public enum ThemeProfile
{
    /// <summary>The desktop heads (Linux, Windows): every <see cref="BazaarControlStyles"/> style.</summary>
    Desktop,

    /// <summary>
    /// The phone head (Android): no hover, no focus ring and no desktop control heights, since phone targets are 48 dp and a press
    /// answers with a pressed fill and a haptic. The pressed, disabled and resting fills stay.
    /// </summary>
    Phone,
}
