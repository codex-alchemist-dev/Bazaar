using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Client.PhoneCoach.Avalonia;

/// <summary>
/// Binds a brush property to a theme resource key, live, so a theme switch recolours the strip, the peek and the coach. A running theme
/// that lacks the key leaves the property at its inherited or default value; there is no literal colour to fall back on.
/// </summary>
internal static class ThemeTokens
{
    public static void Bind(Control target, AvaloniaProperty<IBrush?> property, string key) =>
        target.Bind(property, target.GetResourceObservable(key));
}
