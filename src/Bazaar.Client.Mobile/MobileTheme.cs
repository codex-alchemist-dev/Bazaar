using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Live theme bindings for the phone shell's own chrome (doc 93: views name tokens, never literals). Each binds to the
/// <c>Bazaar.*</c> resources the theme applier installs, so a theme switch restyles the phone with no rebuild.
/// </summary>
internal static class MobileTheme
{
    /// <summary>Binds a brush property to a colour token such as <c>color.text.primary</c>.</summary>
    public static void Brush(Control target, AvaloniaProperty<IBrush?> property, string colourToken) =>
        target.Bind(property, target.GetResourceObservable("Bazaar.brush." + colourToken));

    /// <summary>Applies a length token such as <c>space.sm</c> now and whenever the theme changes it.</summary>
    public static void Length(Control target, string lengthToken, Action<double> apply) =>
        target.GetResourceObservable("Bazaar." + lengthToken).Subscribe(new LengthObserver(apply));

    /// <summary>The text a page or screen shows when no view is registered for it: phone body text in the secondary colour, inset.</summary>
    public static TextBlock Placeholder(string text)
    {
        var block = ThemeVisuals.PhoneBodyType(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        Brush(block, TextBlock.ForegroundProperty, "color.text.secondary");
        Length(block, "space.lg", space => block.Margin = new Thickness(space));
        return block;
    }

    private sealed class LengthObserver(Action<double> apply) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value)
        {
            if (value is double d) apply(d);
        }
    }
}
