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
using Bazaar.Client.Motion;

namespace Bazaar.Client.Motion.Avalonia;

/// <summary>
/// The in-window notice (doc 101 section 6 "In-window notices"; doc 93 catalogue row "Bottom sheet", desktop column): a short message
/// such as a command's honest result, shown as a sheet over the window's content instead of a separate OS window. A scrim in the
/// theme's ink (the darker of <c>color.background.base</c> and <c>color.text.primary</c>) at <c>material.scrim.opacity</c> covers the
/// content; on it sits a card on <c>color.surface.overlay</c> with a hairline, the <c>elevation.overlay.*</c> shadow, the sheet radius
/// (<c>radius.lg</c>), the title as a <see cref="ThemeVisuals.Heading"/>, the text as
/// <see cref="ThemeVisuals.Body"/> and one primary OK button. The card enters with the dialog fade and a 6 px drop over
/// <c>motion.duration.sheet</c> scaled by <c>motion.scale.desktop</c>; under reduced motion it only fades, over
/// <c>motion.duration.reduced</c>. Esc and Enter close it; Space presses OK; while it shows it takes every other key, and its root
/// carries <see cref="ModalClass"/> so window-level key layers stand aside, so nothing behind it acts. Focus moves to the OK button and
/// returns to the control that had it when the last queued notice closes. A hidden window shows its notice once it is visible. Notices on one window queue: the next
/// shows when the current one closes, so they never stack. Call on the UI thread.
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
            // Only the first notice of a run records where focus was; the queued ones after it hand focus back to the same place.
            _returnFocus ??= host.FocusManager?.GetFocusedElement();
            _layer = layer;
            Current = Build(title, text);
            Fit(layer, Current);
            layer.PropertyChanged += OnLayerChanged;
            layer.Children.Add(Current);
            // Focus moves in at once, so no key typed in the meantime reaches the control behind.
            ((Button)Current.Tag!).Focus(NavigationMethod.Tab);
            Enter(Current);
        }

        public void CloseCurrent()
        {
            if (Current is not { } sheet) return;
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
                return;
            }

            var back = _returnFocus;
            _returnFocus = null;
            back?.Focus();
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
            ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.overlay");
            ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
            ThemeBinding.BindRadius(card, "radius.lg");
            ThemeBinding.BindLength(card, "space.xl", x => card.Padding = new Thickness(x));
            ThemeBinding.BindLength(card, "layout.sheet.width", w => card.Width = w);
            Shadow(card);
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            AutomationProperties.SetName(card, title);

            var root = new Grid { Children = { scrim, card }, Tag = ok };
            root.Classes.Add(ModalClass);
            AutomationProperties.SetAutomationId(root, AutomationId);
            root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            // A window narrower than the sheet keeps a margin on both sides.
            root.SizeChanged += (_, e) =>
            {
                card.MaxWidth = Math.Max(0, e.NewSize.Width - (2 * card.Padding.Left));
            };
            return root;
        }

        // Esc and Enter close the notice. Tab moves within it and Space presses the focused button; every other key stops here, so
        // nothing behind the scrim acts on it.
        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                case Key.Enter:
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

        // The card fades in and drops 6 px into place over the desktop sheet duration; reduced motion fades only, over the reduced
        // duration. Focus goes to OK once the sheet is in the tree.
        private static void Enter(Grid root)
        {
            var card = (Border)root.Children[1];
            var ok = (Button)root.Tag!;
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
                    ok.Focus(NavigationMethod.Tab);
                },
                DispatcherPriority.Loaded);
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
