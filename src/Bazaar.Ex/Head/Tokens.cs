using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Ex.Head;

/// <summary>
/// Binds the key layer's views to theme tokens (doc 101 section 2), so every colour, length and family comes from the applied theme and a
/// live theme switch restyles them. Resource keys follow doc 27: <c>Bazaar.&lt;token&gt;</c> holds the value and
/// <c>Bazaar.brush.&lt;token&gt;</c> the brush. A token the resources do not hold leaves the property at its default.
/// </summary>
internal static class Tokens
{
    /// <summary>Binds <paramref name="property"/> to the brush of colour token <paramref name="token"/>.</summary>
    public static T Brush<T>(this T control, AvaloniaProperty property, string token)
        where T : Control
    {
        control.Bind(property, control.GetResourceObservable("Bazaar.brush." + token));
        return control;
    }

    /// <summary>
    /// Binds <paramref name="property"/> to the window resource <paramref name="materialKey"/>, the material brush the desktop shell
    /// publishes for a chrome surface (doc 93, Materials: translucent where the policy allows it, the opaque fallback otherwise), and to
    /// colour token <paramref name="fallbackToken"/> while the window has no such resource.
    /// </summary>
    public static T Material<T>(this T control, AvaloniaProperty property, string materialKey, string fallbackToken)
        where T : Control
    {
        IBrush? material = null, fallback = null;
        void Apply() => control.SetValue(property, material ?? fallback);
        control.GetResourceObservable(materialKey).Subscribe(new Observer(value =>
        {
            material = value as IBrush;
            Apply();
        }));
        control.GetResourceObservable("Bazaar.brush." + fallbackToken).Subscribe(new Observer(value =>
        {
            fallback = value as IBrush;
            Apply();
        }));
        return control;
    }

    /// <summary>Binds <paramref name="property"/> (a double) to length or number token <paramref name="token"/>.</summary>
    public static T Number<T>(this T control, AvaloniaProperty property, string token)
        where T : Control
    {
        control.Bind(property, control.GetResourceObservable("Bazaar." + token, value => value is double d ? d : AvaloniaProperty.UnsetValue));
        return control;
    }

    /// <summary>Binds <paramref name="property"/> (a font family) to family token <paramref name="token"/>.</summary>
    public static T Family<T>(this T control, AvaloniaProperty property, string token)
        where T : Control
    {
        control.Bind(property, control.GetResourceObservable("Bazaar." + token, value => value is FontFamily f ? f : AvaloniaProperty.UnsetValue));
        return control;
    }

    /// <summary>
    /// Calls <paramref name="apply"/> with a reader of the current values of <paramref name="tokens"/> once all of them resolve, and again
    /// whenever one changes. For values built from several tokens: a padding, a corner radius, a margin.
    /// </summary>
    public static T With<T>(this T control, Action<T, Func<string, double>> apply, params string[] tokens)
        where T : Control
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            control.GetResourceObservable("Bazaar." + token).Subscribe(new Observer(value =>
            {
                if (value is double d)
                {
                    values[token] = d;
                }
                else
                {
                    values.Remove(token);
                }

                if (values.Count == tokens.Length)
                {
                    apply(control, key => values[key]);
                }
            }));
        }

        return control;
    }

    /// <summary>
    /// Fills <paramref name="border"/> with the theme's ink: the darker of <c>color.background.base</c> and <c>color.text.primary</c>, so a
    /// scrim darkens what is behind it on a light theme as on a dark one (as the notice sheet of doc 101 section 6 does).
    /// </summary>
    public static Border Ink(this Border border)
    {
        Color? background = null, text = null;
        void Update()
        {
            if ((background, text) is ({ } b, { } t))
            {
                border.Background = new SolidColorBrush(Luminance(b) <= Luminance(t) ? b : t);
            }
            else if ((background ?? text) is { } only)
            {
                border.Background = new SolidColorBrush(only);
            }
        }

        border.GetResourceObservable("Bazaar.color.background.base").Subscribe(new Observer(value =>
        {
            background = value as Color?;
            Update();
        }));
        border.GetResourceObservable("Bazaar.color.text.primary").Subscribe(new Observer(value =>
        {
            text = value as Color?;
            Update();
        }));
        return border;
    }

    /// <summary>Binds a border's corner radius to one radius token.</summary>
    public static Border Radius(this Border border, string token) =>
        border.With((b, v) => b.CornerRadius = new CornerRadius(v(token)), token);

    private static double Luminance(Color c) => (0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B);

    private sealed class Observer(Action<object?> next) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => next(value);
    }
}
