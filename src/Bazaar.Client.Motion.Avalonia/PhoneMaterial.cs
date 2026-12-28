using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>Which phone chrome a translucent surface is, which decides its opaque fallback (doc 93 Materials).</summary>
public enum PhoneSurface
{
    /// <summary>The top chat-name strip; opaque fallback <c>material.fallback.chrome</c>.</summary>
    Strip,

    /// <summary>The radial menu's discs; opaque fallback <c>material.fallback.sheet</c>.</summary>
    Radial,

    /// <summary>A bottom or long-press sheet; opaque fallback <c>material.fallback.sheet</c>.</summary>
    Sheet,
}

/// <summary>
/// Translucent phone chrome (doc 93 "Desktop and phone split", Material: translucent sheets, top strip and radial, opaque message list;
/// doc 101 section 6.1). A surface is the theme's material tint at <c>material.opacity</c> over whatever lies behind it, the same rule
/// <c>MaterialBrushes</c> follows on the desktop; the theme validator checks text on that tint against the worst-case backdrop. It turns
/// opaque (the <c>material.fallback.*</c> colour) when the theme's <c>material.mode</c> is <c>opaque</c> or when <see cref="OpaqueProperty"/>
/// is set on the surface or any ancestor. The phone shell sets that property from the head's material policy
/// (<c>PhoneShell.ApplyMaterials</c>): the system "reduce transparency" setting, battery saver, a missed frame budget or the person's
/// <c>client.materials</c> choice. Message lists and other long-form text never use this; they stay on opaque tokens.
/// </summary>
public static class PhoneMaterial
{
    /// <summary>
    /// Forces the opaque fallback on this control and every descendant (inherited). Default false: translucent where the theme allows it.
    /// </summary>
    public static readonly AttachedProperty<bool> OpaqueProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Opaque", typeof(PhoneMaterial), defaultValue: false, inherits: true);

    /// <summary>The resource key of the default tint: the <c>material.tint</c> brush.</summary>
    public const string TintKey = "Bazaar.brush.material.tint";

    /// <summary>Whether <paramref name="control"/> draws its phone chrome opaque.</summary>
    public static bool GetOpaque(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(OpaqueProperty);
    }

    /// <summary>Forces (true) or releases (false) the opaque fallback on <paramref name="control"/> and its descendants.</summary>
    public static void SetOpaque(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(OpaqueProperty, value);
    }

    /// <summary>
    /// Binds <paramref name="property"/> of <paramref name="target"/> to the material brush of <paramref name="surface"/>, live: it follows
    /// a theme switch and <see cref="OpaqueProperty"/>. It is an ordinary local binding, so binding the property to something else later
    /// replaces it (and stops its resource subscriptions).
    /// </summary>
    /// <param name="target">The control to paint.</param>
    /// <param name="property">The brush property, such as <c>Border.BackgroundProperty</c>.</param>
    /// <param name="surface">Which chrome it is, for the opaque fallback.</param>
    /// <param name="tintKey">The brush resource whose colour is the tint, such as the doc 93 alias <c>Bazaar.Strip.Surface</c>; default
    /// <see cref="TintKey"/>.</param>
    public static IDisposable Bind(Control target, AvaloniaProperty<IBrush?> property, PhoneSurface surface, string tintKey = TintKey)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(property);
        return target.Bind(property, Observe(target, surface, tintKey));
    }

    /// <summary>
    /// The material brush of <paramref name="surface"/> for <paramref name="target"/>, as an observable that reports on subscribe and on
    /// every change of the tint, the fallback, <c>material.opacity</c>, <c>material.mode</c> or <see cref="OpaqueProperty"/>.
    /// </summary>
    public static IObservable<IBrush?> Observe(Control target, PhoneSurface surface, string tintKey = TintKey)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tintKey);
        return new MaterialObservable(target, surface, tintKey);
    }

    /// <summary>The brush resource key of the opaque fallback for <paramref name="surface"/>.</summary>
    public static string FallbackKey(PhoneSurface surface) => surface == PhoneSurface.Strip
        ? "Bazaar.brush.material.fallback.chrome"
        : "Bazaar.brush.material.fallback.sheet";

    /// <summary>True when a surface with these inputs is drawn translucent.</summary>
    public static bool IsTranslucent(bool forcedOpaque, string? mode, double opacity) =>
        !forcedOpaque && mode != "opaque" && opacity < 1;

    private sealed class MaterialObservable(Control target, PhoneSurface surface, string tintKey) : IObservable<IBrush?>
    {
        public IDisposable Subscribe(IObserver<IBrush?> observer)
        {
            var state = new State(observer);
            IDisposable[] subscriptions =
            [
                target.GetResourceObservable(tintKey).Subscribe(new Observer<object?>(v => state.Tint = (v as ISolidColorBrush)?.Color)),
                target.GetResourceObservable(FallbackKey(surface)).Subscribe(new Observer<object?>(v => state.Fallback = (v as ISolidColorBrush)?.Color)),
                target.GetResourceObservable("Bazaar.material.opacity").Subscribe(new Observer<object?>(v => state.Opacity = v as double?)),
                target.GetResourceObservable("Bazaar.material.mode").Subscribe(new Observer<object?>(v => state.Mode = v as string)),
                target.GetObservable(OpaqueProperty).Subscribe(new Observer<bool>(v => state.Forced = v)),
            ];
            state.Ready();
            return new Subscriptions(subscriptions);
        }
    }

    private sealed class Subscriptions(IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items) item.Dispose();
        }
    }

    private sealed class State(IObserver<IBrush?> observer)
    {
        private Color? _tint;
        private Color? _fallback;
        private double? _opacity;
        private string? _mode;
        private bool _forced;
        private bool _ready;
        private Color? _shownColour;
        private double _shownOpacity = -1;

        public Color? Tint { set { _tint = value; Update(); } }

        public Color? Fallback { set { _fallback = value; Update(); } }

        public double? Opacity { set { _opacity = value; Update(); } }

        public string? Mode { set { _mode = value; Update(); } }

        public bool Forced { set { _forced = value; Update(); } }

        // Every input has reported its current value once; report the first brush.
        public void Ready()
        {
            _ready = true;
            Update();
        }

        // Translucent: the tint at the material opacity. Opaque: the fallback colour (the tint, if the theme has no fallback yet). A brush
        // is reported only when what it shows changes, so a resource change elsewhere does not churn the property.
        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            Color? colour;
            double opacity;
            if (_opacity is double o && _tint is Color tint && IsTranslucent(_forced, _mode, o))
            {
                (colour, opacity) = (tint, o);
            }
            else
            {
                (colour, opacity) = (_fallback ?? _tint, 1);
            }

            if (colour is not Color shown || (shown == _shownColour && opacity == _shownOpacity))
            {
                return;
            }

            (_shownColour, _shownOpacity) = (shown, opacity);
            observer.OnNext(new SolidColorBrush(shown, opacity));
        }
    }

    private sealed class Observer<T>(Action<T> onNext) : IObserver<T>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(T value) => onNext(value);
    }
}
