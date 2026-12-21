using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Motion;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The in-window notice (doc 101 section 6 "In-window notices"; doc 93 catalogue row "Bottom sheet", desktop column): a short message
/// such as a command's honest result, shown as a sheet over the window's content instead of a separate OS window. A scrim in the
/// theme's ink (the darker of <c>color.background.base</c> and <c>color.text.primary</c>) at <c>material.scrim.opacity</c> covers the
/// content; on it sits a card on the window's sheet material (<c>Bazaar.brush.material.sheet</c>, which the shell publishes: translucent
/// where the material policy allows it, doc 93 "Materials") or, in a window without one, <c>color.surface.overlay</c>, with a hairline,
/// the <c>elevation.overlay.*</c> shadow, the sheet radius
/// (<c>radius.lg</c>), the title as a <see cref="ThemeVisuals.Heading"/>, the text as
/// <see cref="ThemeVisuals.Body"/> and one primary OK button. The card enters with the dialog fade and a 6 px drop over
/// <c>motion.duration.sheet</c> scaled by <c>motion.scale.desktop</c>; under reduced motion it only fades, over
/// <c>motion.duration.reduced</c>. A notice is shown by a program event, so it never moves the keyboard focus (doc 45: "Focus moves
/// only when the person moves it"; doc 100 section 3.4): the window's key handler takes the keys while it shows. Esc and Enter close it
/// and Space presses OK; Tab moves the focus into it, onto OK, and from there Tab cycles inside it; every other key, and typed text,
/// stops there, so nothing behind it acts. Its root carries <see cref="ModalClass"/> and sits on the overlay layer, so window-level key
/// layers stand aside. Focus the person moved into the sheet goes back to where it was when the last queued notice closes; focus that
/// stayed outside is never touched. The card is an assertive live region, so a screen reader reads the notice as it appears. A hidden
/// window shows its notice once it is visible. Notices on one window queue: the next shows when the current one closes, so they never
/// stack. Call on the UI thread.
/// </summary>
public static class NoticeSheet
{
    /// <summary>How far the card drops as it enters, in device-independent pixels (doc 93: "Dialog fade and 6 px drop").</summary>
    public const double DropDistance = 6;

    /// <summary>The automation id of the sheet's root, for UI tests.</summary>
    public const string AutomationId = "bazaar.notice";

    /// <summary>
    /// The style class on the sheet's root that marks it modal. Key layers at the window level (the mnemonic host) stand aside while
    /// focus is inside an element with this class, so keys typed at a notice never act behind it.
    /// </summary>
    public const string ModalClass = "bazaar-modal";

    /// <summary>
    /// The window resource the card's background comes from when it exists: the sheet material the desktop shell publishes
    /// (<c>Bazaar.Client.Shell.ShellMaterials.SheetBrushKey</c>). Without it the card is on <c>color.surface.overlay</c>.
    /// </summary>
    public const string SheetBrushKey = "Bazaar.brush.material.sheet";

    /// <summary>The text of the one button.</summary>
    public const string OkText = "OK";

    // The card is as wide as a sheet (layout.sheet.width) unless the window is narrower.
    private const double _fallbackWidth = 448;

    private static readonly ConditionalWeakTable<TopLevel, State> _states = [];

    /// <summary>
    /// Shows a notice over <paramref name="host"/>'s content, or queues it behind the one showing. A window that is not open yet, or is
    /// hidden, shows it once it is visible.
    /// </summary>
    public static void Show(TopLevel host, string title, string text)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        var state = _states.GetValue(host, h => new State(h));
        state.Queue.Enqueue((title, text));
        if (state.Current is null) state.ShowNext();
    }

    /// <summary>The notice showing over <paramref name="host"/> now, or null.</summary>
    public static Control? Current(TopLevel host) =>
        _states.TryGetValue(host, out var state) ? state.Current : null;

    /// <summary>How many notices wait behind the one showing over <paramref name="host"/>.</summary>
    public static int Queued(TopLevel host) =>
        _states.TryGetValue(host, out var state) ? state.Queue.Count : 0;

    /// <summary>Closes the notice showing over <paramref name="host"/>, as OK, Esc or Enter does, and shows the next one queued.</summary>
    public static void Close(TopLevel host)
    {
        if (_states.TryGetValue(host, out var state)) state.CloseCurrent();
    }

    private sealed class State(TopLevel host)
    {
        private bool _waiting;
        private bool _listening;
        private IInputElement? _returnFocus;
        private OverlayLayer? _layer;

        public Queue<(string Title, string Text)> Queue { get; } = new();

        public Grid? Current { get; private set; }

        public void ShowNext()
        {
            if (Current is not null || Queue.Count == 0) return;
            // A hidden window (not opened yet, or hidden while preloading) shows the notice once it is visible, never into nothing.
            if ((host is Window { IsVisible: false }) || OverlayLayer.GetOverlayLayer(host) is not { } layer)
            {
                Wait();
                return;
            }

            var (title, text) = Queue.Dequeue();
            // Only the first notice of a run records where focus was, for when the person moves it into the sheet; the queued ones
            // after it hand focus back to the same place.
            if (!_listening) _returnFocus = host.FocusManager?.GetFocusedElement();
            _layer = layer;
            Current = Build(title, text);
            Fit(layer, Current);
            layer.PropertyChanged += OnLayerChanged;
            layer.Children.Add(Current);
            // The focus stays where it is; the window's key handler takes the keys from now on, so none reaches the control behind.
            Listen(true);
            Enter(Current);
        }

        public void CloseCurrent()
        {
            if (Current is not { } sheet) return;
            // Focus the person moved into the sheet leaves with it; anything else keeps its focus.
            var focusWasInside = FocusInside(sheet);
            if (_layer is { } layer)
            {
                layer.PropertyChanged -= OnLayerChanged;
                layer.Children.Remove(sheet);
            }

            Current = null;
            _layer = null;
            if (Queue.Count > 0)
            {
                ShowNext();
                if (focusWasInside && Current is { Tag: Button next }) next.Focus(NavigationMethod.Tab);
                return;
            }

            Listen(false);
            var back = _returnFocus;
            _returnFocus = null;
            if (focusWasInside) back?.Focus();
        }

        private bool FocusInside(Visual sheet) =>
            host.FocusManager?.GetFocusedElement() is Visual focused && (ReferenceEquals(focused, sheet) || sheet.IsVisualAncestorOf(focused));

        // The window's tunnel handlers run before any control in it, so the keys reach the sheet wherever the focus is.
        private void Listen(bool on)
        {
            if (on == _listening) return;
            _listening = on;
            if (on)
            {
                host.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
                host.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
            }
            else
            {
                host.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
                host.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
            }
        }

        // Waits until the window is visible (shown or shown again) or, for any other top level, until its next layout, then tries again.
        private void Wait()
        {
            if (_waiting) return;
            _waiting = true;
            if (host is Window window && !window.IsVisible)
            {
                window.PropertyChanged += OnWindowChanged;
            }
            else
            {
                host.LayoutUpdated += OnLaidOut;
            }
        }

        private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != Visual.IsVisibleProperty || e.NewValue is not true) return;
            ((Window)host).PropertyChanged -= OnWindowChanged;
            Retry();
        }

        private void OnLaidOut(object? sender, EventArgs e)
        {
            host.LayoutUpdated -= OnLaidOut;
            Retry();
        }

        private void Retry()
        {
            _waiting = false;
            Dispatcher.UIThread.Post(ShowNext, DispatcherPriority.Loaded);
        }

        private void OnLayerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty && sender is OverlayLayer layer && Current is { } sheet) Fit(layer, sheet);
        }

        // The overlay layer is a canvas, so the sheet is sized to it by hand to cover the whole window.
        private static void Fit(OverlayLayer layer, Control sheet)
        {
            var size = layer.Bounds.Size;
            if (size.Width <= 0 || size.Height <= 0) size = layer.AvailableSize;
            sheet.Width = size.Width;
            sheet.Height = size.Height;
        }

        private Grid Build(string title, string text)
        {
            var scrim = new Border();
            Ink(scrim, ink => scrim.Background = new SolidColorBrush(ink));
            ThemeBinding.BindLength(scrim, "material.scrim.opacity", o => scrim.Opacity = o);

            var ok = ThemeVisuals.Primary(new Button { Content = OkText, HorizontalAlignment = HorizontalAlignment.Right });
            AutomationProperties.SetAutomationId(ok, AutomationId + ".ok");
            ok.Click += (_, _) => CloseCurrent();

            var heading = ThemeVisuals.Heading(title);
            AutomationProperties.SetControlTypeOverride(heading, AutomationControlType.Header);
            var body = ThemeVisuals.Body(text);
            var stack = new StackPanel { Children = { heading, body, ok } };
            ThemeBinding.BindLength(stack, "space.md", x => stack.Spacing = x);
            ThemeBinding.BindLength(ok, "space.sm", x => ok.Margin = new Thickness(0, x, 0, 0));

            var card = new Border
            {
                Child = stack,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Width = _fallbackWidth,
                // The start of the entrance (Enter): transparent and lifted by the drop distance.
                Opacity = 0,
                RenderTransform = new TranslateTransform(0, -DropDistance),
            };
            SheetMaterial(card);
            ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
            ThemeBinding.BindRadius(card, "radius.lg");
            ThemeBinding.BindLength(card, "space.xl", x => card.Padding = new Thickness(x));
            ThemeBinding.BindLength(card, "layout.sheet.width", w => card.Width = w);
            Shadow(card);
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            AutomationProperties.SetName(card, title);
            // The focus does not move to the notice, so a screen reader learns of it from the live region instead.
            AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Assertive);

            var root = new Grid { Children = { scrim, card }, Tag = ok };
            root.Classes.Add(ModalClass);
            AutomationProperties.SetAutomationId(root, AutomationId);
            // A window narrower than the sheet keeps a margin on both sides.
            root.SizeChanged += (_, e) =>
            {
                card.MaxWidth = Math.Max(0, e.NewSize.Width - (2 * card.Padding.Left));
            };
            return root;
        }

        // Esc and Enter close the notice. Tab from outside moves the focus onto OK (the person's own key) and inside it cycles; Space
        // presses the focused button inside, or OK from outside. Every other key stops here, so nothing behind the scrim acts on it.
        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (Current is not { Tag: Button ok } sheet) return;
            var inside = FocusInside(sheet);
            switch (e.Key)
            {
                case Key.Escape:
                case Key.Enter:
                    e.Handled = true;
                    CloseCurrent();
                    break;
                case Key.Tab when !inside:
                    e.Handled = true;
                    ok.Focus(NavigationMethod.Tab);
                    break;
                case Key.Space when !inside:
                    e.Handled = true;
                    CloseCurrent();
                    break;
                case Key.Tab:
                case Key.Space:
                    break;
                default:
                    e.Handled = true;
                    break;
            }
        }

        // Typed text never reaches a text box behind the scrim.
        private void OnTextInput(object? sender, TextInputEventArgs e) => e.Handled = true;

        // The card fades in and drops 6 px into place over the desktop sheet duration; reduced motion fades only, over the reduced
        // duration.
        private static void Enter(Grid root)
        {
            var card = (Border)root.Children[1];
            var reduced = MotionHost.Settings.Effective == MotionLevel.Reduced || (root.TryFindResource("Bazaar.reducedMotion", out var flag) && flag is true);
            var duration = reduced
                ? Number(root, "motion.duration.reduced")
                : Number(root, "motion.duration.sheet") * (Number(root, "motion.scale.desktop") is var scale and > 0 ? scale : 1);
            var transform = (TranslateTransform)card.RenderTransform!;
            // The card was built transparent and 6 px up. Reduced motion drops the travel before any transition exists, so it snaps.
            if (reduced) transform.Y = 0;
            if (duration > 0)
            {
                var time = TimeSpan.FromMilliseconds(duration);
                var easing = new CubicEaseOut();
                card.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = time, Easing = easing }];
                transform.Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = time, Easing = easing }];
            }

            Dispatcher.UIThread.Post(
                () =>
                {
                    card.Opacity = 1;
                    transform.Y = 0;
                },
                DispatcherPriority.Loaded);
        }

        // The window's sheet material when the shell published one (translucent or its opaque fallback, doc 93), otherwise the
        // overlay surface token.
        private static void SheetMaterial(Border card)
        {
            IBrush? material = null, overlay = null;
            void Apply() => card.Background = material ?? overlay;
            card.GetResourceObservable(SheetBrushKey).Subscribe(new BrushObserver(b => { material = b; Apply(); }));
            card.GetResourceObservable("Bazaar.brush.color.surface.overlay").Subscribe(new BrushObserver(b => { overlay = b; Apply(); }));
        }

        // The overlay elevation (doc 101 section 2): a soft shadow in the ink colour on Graphite and Paper; on Void it disappears
        // into the black, where the tonal step and the hairline carry the card.
        private static void Shadow(Border card)
        {
            Color? ink = null;
            double y = 0, blur = 0, opacity = 0;
            void Apply()
            {
                if (ink is not { } c || opacity <= 0)
                {
                    // A theme without overlay elevation (or a switch to one) has no shadow, not the last theme's.
                    card.BoxShadow = default;
                    return;
                }

                card.BoxShadow = new BoxShadows(new BoxShadow { OffsetY = y, Blur = blur, Color = new Color((byte)Math.Round(opacity * 255), c.R, c.G, c.B) });
            }

            Ink(card, c => { ink = c; Apply(); });
            ThemeBinding.BindLength(card, "elevation.overlay.y", v => { y = v; Apply(); });
            ThemeBinding.BindLength(card, "elevation.overlay.blur", v => { blur = v; Apply(); });
            ThemeBinding.BindLength(card, "elevation.overlay.opacity", v => { opacity = v; Apply(); });
        }

        // The theme's ink: the darker of the base background and the primary text, so the scrim and the shadow darken on a light
        // theme as on a dark one.
        private static void Ink(Control control, Action<Color> apply)
        {
            Color? background = null, text = null;
            void Update()
            {
                if (background is { } b && text is { } t) apply(Luminance(b) <= Luminance(t) ? b : t);
                else if ((background ?? text) is { } only) apply(only);
            }

            control.GetResourceObservable("Bazaar.color.background.base").Subscribe(new ColourObserver(c => { background = c; Update(); }));
            control.GetResourceObservable("Bazaar.color.text.primary").Subscribe(new ColourObserver(c => { text = c; Update(); }));
        }

        private static double Luminance(Color c) => (0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B);

        private static double Number(Control control, string token) =>
            control.TryFindResource("Bazaar." + token, out var value) && value is double d ? d : 0;
    }

    private sealed class BrushObserver(Action<IBrush?> onNext) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => onNext(value as IBrush);
    }

    private sealed class ColourObserver(Action<Color> onNext) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value)
        {
            if (value is Color colour) onNext(colour);
        }
    }
}
