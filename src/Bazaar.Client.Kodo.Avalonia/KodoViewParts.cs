using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Client.Kodo;

/// <summary>
/// Theme bindings shared by the Kodo views. Colours, sizes and spacing come from theme tokens only (one theme file drives every head),
/// bound live so a theme switch restyles an open view.
/// </summary>
internal static class KodoViewParts
{
    internal const string SecondaryTextToken = "Bazaar.brush.color.text.secondary";
    internal const string MutedTextToken = "Bazaar.brush.color.text.muted";
    internal const string BorderToken = "Bazaar.brush.color.border.default";

    /// <summary>
    /// Binds <paramref name="property"/> to the brush resource <paramref name="token"/>, or to <paramref name="fallbackToken"/> when the
    /// running theme does not define it. With neither defined the property keeps its inherited value.
    /// </summary>
    internal static void Bind(Control target, AvaloniaProperty<IBrush?> property, string token, string fallbackToken = KodoStateTokens.Fallback)
    {
        var app = Application.Current;
        var key = app is not null && !app.TryGetResource(token, app.ActualThemeVariant, out _) ? fallbackToken : token;
        target.Bind(property, target.GetResourceObservable(key));
    }

    /// <summary>Binds a length token (such as <c>space.sm</c> or <c>font.size.title</c>) and applies it now and on every theme change.</summary>
    internal static void Length(Control target, string lengthToken, Action<double> apply) =>
        target.GetResourceObservable("Bazaar." + lengthToken).Subscribe(new LengthObserver(apply));

    /// <summary>A stack whose spacing follows <paramref name="spacingToken"/>.</summary>
    // A row of short facts that wraps onto the next line in a narrow pane, so long text is never clipped at the pane edge.
    internal static WrapPanel Row(string spacingToken)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        Length(row, spacingToken, space =>
        {
            row.ItemSpacing = space;
            row.LineSpacing = space;
        });
        return row;
    }

    internal static StackPanel Stack(string spacingToken, Orientation orientation = Orientation.Vertical)
    {
        var stack = new StackPanel { Orientation = orientation };
        Length(stack, spacingToken, space => stack.Spacing = space);
        return stack;
    }

    /// <summary>A view's outer margin: the large space on every side.</summary>
    internal static T Inset<T>(T control)
        where T : Control
    {
        Length(control, "space.lg", space => control.Margin = new Thickness(space));
        return control;
    }

    internal static void Name(StyledElement target, string name) => AutomationProperties.SetName(target, name);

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
