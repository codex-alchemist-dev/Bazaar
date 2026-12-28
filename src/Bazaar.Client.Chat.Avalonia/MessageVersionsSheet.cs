using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// The edit history of one message, shown in the chat when the person opens its "edited" marker (docs/design/27, GC message pipeline
/// item 1: "the view shows the latest with an 'edited' marker and opens the history"; doc 01: edits keep every version). A sheet over the
/// chat column, in the window: a scrim in the theme's scrim opacity, and on it a card on <c>color.surface.overlay</c> with a hairline and
/// the sheet radius. It lists every version the server returns, oldest first, each with its time in the viewer's zone and its full text;
/// nothing is hidden or merged, since the log is append-only. Esc or the close button closes it; while it shows it takes the keys (its root
/// carries <see cref="NoticeSheet.ModalClass"/>, so window-level key layers stand aside). In phone UI (<see cref="ThemeVisuals.IsPhoneProperty"/>)
/// the close button is at least 48 dp square (doc 101 section 6.1 Targets).
/// </summary>
public sealed class MessageVersionsSheet : Grid
{
    /// <summary>The automation id of the sheet's root, for UI tests.</summary>
    public const string AutomationId = "bazaar.chat.versions";

    /// <summary>The sheet's heading.</summary>
    public const string HeadingText = "Edit history";

    /// <summary>What the sheet says while the versions load.</summary>
    public const string LoadingText = "Loading versions";

    /// <summary>What the sheet says when the server has no history for the viewer (it does not say whether the message is gone or hidden).</summary>
    public const string NoHistoryText = "No versions to show. The message may be gone, or you may not have access to its history.";

    /// <summary>What the sheet says when the versions could not be fetched.</summary>
    public const string FailedText = "The versions could not be loaded. Check your connection, then open them again.";

    private readonly StackPanel _list;
    private readonly Button _close;
    private readonly TextBlock _summary;

    /// <summary>Builds the sheet for <paramref name="line"/>, showing <see cref="LoadingText"/> until the versions arrive.</summary>
    /// <param name="line">The edited message.</param>
    public MessageVersionsSheet(ChatLine line)
    {
        Line = line ?? throw new ArgumentNullException(nameof(line));

        var scrim = new Border();
        Ink(scrim, ink => scrim.Background = new SolidColorBrush(ink));
        ThemeBinding.BindLength(scrim, "material.scrim.opacity", o => scrim.Opacity = o);
        scrim.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Close();
        };

        var heading = ThemeVisuals.Heading(HeadingText);
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetControlTypeOverride(heading, AutomationControlType.Header);
        _close = new Button
        {
            Content = new BazaarIcon { Kind = IconKind.Close, Size = ThemeVisuals.BodySize + 2, IsDecorative = true },
            VerticalAlignment = VerticalAlignment.Center,
        };
        _close.Classes.Add("subtle");
        AutomationProperties.SetName(_close, "Close edit history");
        ToolTip.SetTip(_close, "Close (Esc)");
        _close.Click += (_, _) => Close();
        DockPanel.SetDock(_close, Dock.Right);
        var top = new DockPanel { Children = { _close, heading } };

        _summary = ThemeVisuals.Caption(string.Empty);
        _summary.TextWrapping = TextWrapping.Wrap;
        _list = new StackPanel();
        ThemeBinding.BindLength(_list, "space.lg", x => _list.Spacing = x);
        var scroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        var stack = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_summary, Dock.Top);
        stack.Children.Add(top);
        stack.Children.Add(_summary);
        stack.Children.Add(scroll);
        ThemeBinding.BindLength(stack, "space.md", x =>
        {
            _summary.Margin = new Thickness(0, x / 4, 0, x);
        });

        var card = new Border
        {
            Child = stack,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.overlay");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.lg");
        ThemeBinding.BindLength(card, "space.xl", x => card.Padding = new Thickness(x));
        ThemeBinding.BindLength(card, "layout.sheet.width", w => card.Width = w);
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(card, HeadingText);
        // A chat column narrower than the sheet keeps a margin on both sides, and a long history scrolls inside the card.
        SizeChanged += (_, e) =>
        {
            double margin = card.Padding.Left;
            card.MaxWidth = Math.Max(0, e.NewSize.Width - (2 * margin));
            card.MaxHeight = Math.Max(0, e.NewSize.Height - (2 * margin));
        };

        Children.Add(scrim);
        Children.Add(card);
        Classes.Add(NoticeSheet.ModalClass);
        AutomationProperties.SetAutomationId(this, AutomationId);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ShowNote(LoadingText);
    }

    /// <summary>The message whose versions the sheet shows.</summary>
    public ChatLine Line { get; }

    /// <summary>The versions now listed, oldest first; empty while loading or when a note shows instead.</summary>
    public IReadOnlyList<MessageVersion> Versions { get; private set; } = [];

    /// <summary>The note shown instead of versions (loading, none, failed), or null while versions are listed.</summary>
    public string? Note { get; private set; }

    /// <summary>The time label of each listed version, in order, for tests.</summary>
    public IReadOnlyList<string> TimeLabels { get; private set; } = [];

    /// <summary>True once the sheet was closed.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Raised once, when the sheet closes (Esc, the close button or a click on the scrim).</summary>
    public event EventHandler? Closed;

    /// <summary>The close button, which takes focus when the sheet opens.</summary>
    internal Button CloseButton => _close;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVisuals.IsPhoneProperty) ApplyProfile();
    }

    // In phone UI the close button is at least 48 dp square (doc 101 section 6.1 Targets); on the desktop it keeps the theme's size.
    private void ApplyProfile()
    {
        if (ThemeVisuals.GetIsPhone(this))
        {
            _close.MinHeight = ThemeVisuals.PhoneMinTarget;
            _close.MinWidth = ThemeVisuals.PhoneMinTarget;
        }
        else
        {
            _close.ClearValue(MinHeightProperty);
            _close.ClearValue(MinWidthProperty);
        }
    }

    /// <summary>Shows a short note instead of the versions.</summary>
    public void ShowNote(string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        Note = note;
        Versions = [];
        TimeLabels = [];
        _summary.Text = string.Empty;
        _summary.IsVisible = false;
        _list.Children.Clear();
        _list.Children.Add(ThemeVisuals.Muted(note));
    }

    /// <summary>
    /// Lists every version of <paramref name="history"/>, oldest first, each with its time read in <paramref name="zone"/> ("Today 14:05",
    /// "Monday 9 Dec 09:12") and its full text. The newest is marked as the current one; one written by someone other than the message's
    /// author (an import withdrawal, doc 01) names who wrote it.
    /// </summary>
    public void ShowHistory(MessageHistory history, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(zone);
        if (history.Versions.Count == 0)
        {
            ShowNote(NoHistoryText);
            return;
        }

        var versions = history.Versions.OrderBy(v => v.VersionNo).ToList();
        Note = null;
        Versions = versions;
        _list.Children.Clear();
        var labels = new List<string>(versions.Count);
        for (int i = 0; i < versions.Count; i++)
        {
            MessageVersion version = versions[i];
            string time = TimeLabel(version.EditedAt, now, zone);
            labels.Add(time);
            _list.Children.Add(Entry(version, i == versions.Count - 1, time));
        }

        TimeLabels = labels;
        _summary.Text = versions.Count == 1 ? "One version, oldest first." : versions.Count.ToString(CultureInfo.InvariantCulture) + " versions, oldest first.";
        _summary.IsVisible = true;
    }

    /// <summary>Closes the sheet. Safe to call more than once.</summary>
    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A version's time in the viewer's zone: the date separator's words, then the clock time ("Yesterday 18:40").</summary>
    public static string TimeLabel(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset local = TimeZoneInfo.ConvertTime(at, zone);
        return ChatGrouping.DayLabel(at, now, zone) + " " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    // One version: its name and time on one line (the current one says so), its editor when that is not the author, then its text.
    private StackPanel Entry(MessageVersion version, bool current, string time)
    {
        var name = ThemeVisuals.Label(current ? "Current version" : "Version " + version.VersionNo.ToString(CultureInfo.InvariantCulture));
        name.VerticalAlignment = VerticalAlignment.Center;
        var when = ThemeVisuals.Caption(time);
        when.VerticalAlignment = VerticalAlignment.Center;
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, when } };
        ThemeBinding.BindLength(meta, "space.sm", x => meta.Spacing = x);
        if (version.EditorId != Line.AuthorId)
        {
            var editor = ThemeVisuals.Caption("by " + (version.EditorId == ChatTimeline.SystemAuthorId ? ChatTimeline.SystemName : "another member"));
            editor.VerticalAlignment = VerticalAlignment.Center;
            meta.Children.Add(editor);
        }

        var text = ThemeVisuals.Body(version.Text);
        var entry = new StackPanel { Children = { meta, text } };
        ThemeBinding.BindLength(entry, "space.xs", x => entry.Spacing = x);
        AutomationProperties.SetName(entry, name.Text + ", " + time);
        return entry;
    }

    // The theme's ink, as the in-window notice uses it: the darker of the base background and the primary text, so the scrim darkens
    // what is behind it on a light theme as on a dark one.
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

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
            case Key.Tab:
            case Key.Space:
            case Key.Enter:
            case Key.Up:
            case Key.Down:
            case Key.PageUp:
            case Key.PageDown:
                break;
            default:
                e.Handled = true;
                break;
        }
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
