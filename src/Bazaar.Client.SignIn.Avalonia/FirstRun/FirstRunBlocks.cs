using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.FirstRun.Avalonia;

/// <summary>
/// The pieces the first-run screens share (doc 100 section 4; doc 101 sections 1.1 and 6): the centred column, a step indicator for a
/// real sequence, a step card, a labelled field with its inline error, a status line that can turn into an error, and the button
/// emphasis that moves with the step. Everything else comes from <see cref="ThemeVisuals"/>. This file lives in the sign-in view
/// project and is linked as source into the create-company, walkthrough and first-task view projects, so the four screens look the
/// same without a shared feature project; the type is internal to each.
/// </summary>
internal static class FirstRunBlocks
{
    /// <summary>The widest the first-run column grows: one centred column of about 560 (doc 101, B7).</summary>
    public const double ColumnWidth = 560;

    /// <summary>The style class of the theme's primary button (<c>ThemeStyleClasses.Primary</c>).</summary>
    public const string PrimaryClass = "primary";

    /// <summary>The style class of the theme's subtle button (<c>ThemeStyleClasses.Subtle</c>).</summary>
    public const string SubtleClass = "subtle";

    /// <summary>The single centred column every first-run screen sits in, its groups set apart by the extra-large space.</summary>
    public static StackPanel Column(params Control[] children)
    {
        // Stretched up to the cap, a capped element is centred in its slot: a narrow window uses its whole width, a wide one adds
        // margin on both sides.
        var column = new StackPanel { MaxWidth = ColumnWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
        ThemeBinding.BindLength(column, "space.xl", gap => column.Spacing = gap);
        // The column breathes at the top and bottom of the window instead of starting at its edge.
        ThemeBinding.BindLength(column, "space.xxl", gap => column.Margin = new Thickness(0, gap));
        foreach (var child in children) column.Children.Add(child);
        return column;
    }

    /// <summary>The screen's header: its one question in display type, then the line under it (the status or a short explanation).</summary>
    public static StackPanel Header(TextBlock display, Control line)
    {
        var header = new StackPanel { Children = { display, line } };
        ThemeBinding.BindLength(header, "space.sm", gap => header.Spacing = gap);
        return header;
    }

    /// <summary>
    /// One step group on a raised card: a heading, an optional hint in the secondary colour, then the group's controls. A screen
    /// shows one card per group and never nests them.
    /// </summary>
    public static Border StepCard(string heading, string? hint, params Control[] children) => StepCard(null, heading, hint, children);

    /// <summary>A <see cref="StepCard(string, string?, Control[])"/> whose heading carries an icon, used sparingly (the owner's profile).</summary>
    public static Border StepCard(IconKind? icon, string heading, string? hint, params Control[] children)
    {
        Control title = ThemeVisuals.Heading(heading);
        if (icon is { } kind)
        {
            var glyph = new BazaarIcon { Kind = kind, Size = ThemeVisuals.HeadingSize, IsDecorative = true, VerticalAlignment = VerticalAlignment.Center };
            ThemeBinding.BindBrush(glyph, BazaarIcon.ForegroundProperty, "color.text.secondary");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, title } };
            ThemeBinding.BindLength(row, "space.sm", gap => row.Spacing = gap);
            title = row;
        }

        var body = new StackPanel { Children = { title } };
        ThemeBinding.BindLength(body, "space.md", gap => body.Spacing = gap);
        if (hint is not null) body.Children.Add(Hint(hint));
        foreach (var child in children) body.Children.Add(child);
        return ThemeVisuals.RaisedCard(body);
    }

    /// <summary>Explanatory text in the secondary colour at body size, capped at the reading measure.</summary>
    public static TextBlock Hint(string text)
    {
        var hint = ThemeVisuals.Body(text);
        ThemeBinding.BindBrush(hint, TextBlock.ForegroundProperty, "color.text.secondary");
        return hint;
    }

    /// <summary>A row of actions, the primary first, set apart by the small space.</summary>
    public static StackPanel Actions(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(row, "space.sm", gap => row.Spacing = gap);
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    /// <summary>
    /// A button with its automation id, left-aligned, with the control radius and the shared padding. Its command reports changes on
    /// the UI thread, since a model may finish its work on a background continuation.
    /// </summary>
    public static Button Button(string text, string id, ICommand command)
    {
        var button = new Button { Content = text, Command = new UiThreadCommand(command), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAutomationId(button, id);
        return ThemeVisuals.Secondary(button);
    }

    /// <summary>A secondary action: the theme's subtle button, no fill until hover.</summary>
    public static Button Subtle(Button button)
    {
        SetEmphasis(button, primary: false);
        return button;
    }

    /// <summary>
    /// Makes <paramref name="button"/> the primary action (the theme's <c>primary</c> class, the accent fill) or a subtle one. For a
    /// button whose emphasis moves as the person goes through the steps; a button that is always the primary action uses
    /// <see cref="ThemeVisuals.Primary"/>.
    /// </summary>
    public static void SetEmphasis(Button button, bool primary)
    {
        button.Classes.Set(PrimaryClass, primary);
        button.Classes.Set(SubtleClass, !primary);
        button.FontWeight = primary ? FontWeight.SemiBold : FontWeight.Medium;
    }

    /// <summary>
    /// A labelled field: the label over the box, an optional hint under it, and an inline error that shows only when
    /// <see cref="Field.SetError"/> gives it text. The box takes the token input style and the label as its accessible name.
    /// </summary>
    public static Field LabelledField(string label, TextBox box, string id, string? hint = null)
    {
        ThemeVisuals.Input(box);
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        var panel = new StackPanel { Children = { ThemeVisuals.Label(label), box } };
        ThemeBinding.BindLength(panel, "space.xs", gap => panel.Spacing = gap);
        if (hint is not null) panel.Children.Add(ThemeVisuals.Caption(hint));
        var error = ErrorLine(id + "-error");
        panel.Children.Add(error.Row);
        return new Field(label, panel, box, error);
    }

    /// <summary>A line that says what went wrong: the alert icon and the sentence in the danger text colour. Hidden while empty.</summary>
    public static ErrorLine ErrorLine(string id)
    {
        var icon = new BazaarIcon { Kind = IconKind.Alert, Size = ThemeVisuals.BodySize, IsDecorative = true, VerticalAlignment = VerticalAlignment.Top };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.danger");
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = ThemeVisuals.LabelSize };
        ThemeBinding.BindLength(text, "font.size.label", size => text.FontSize = size);
        ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, "color.text.danger");
        AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), IsVisible = false, Children = { icon, text } };
        Grid.SetColumn(text, 1);
        AutomationProperties.SetAutomationId(row, id + "-row");
        ThemeBinding.BindLength(row, "space.xs", gap => row.ColumnSpacing = gap + (gap / 2));
        return new ErrorLine(row, text);
    }

    /// <summary>
    /// The screen's status line: one sentence in the secondary colour that says what is happening or what to do. When it reports a
    /// failure (<see cref="StatusLine.SetError"/>) the alert icon shows and the sentence takes the danger colour, so the person sees
    /// what happened without colour being the only signal.
    /// </summary>
    public static StatusLine StatusLine(string id)
    {
        var icon = new BazaarIcon { Kind = IconKind.Alert, Size = ThemeVisuals.BodySize, IsDecorative = true, IsVisible = false, VerticalAlignment = VerticalAlignment.Top };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.danger");
        var text = ThemeVisuals.Body("");
        AutomationProperties.SetAutomationId(text, id);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { icon, text } };
        Grid.SetColumn(text, 1);
        // The gap belongs to the icon, so the sentence starts at the column's edge while the icon is hidden.
        ThemeBinding.BindLength(icon, "space.sm", gap => icon.Margin = new Thickness(0, 0, gap, 0));
        // The two tones come from the theme; the line picks one, so a live theme switch still recolours it.
        var line = new StatusLine(row, text, icon);
        text.GetResourceObservable("Bazaar.brush.color.text.secondary").Subscribe(new Observer(value => line.Tone(value as IBrush, danger: false)));
        text.GetResourceObservable("Bazaar.brush.color.text.danger").Subscribe(new Observer(value => line.Tone(value as IBrush, danger: true)));
        return line;
    }

    /// <summary>Runs <paramref name="update"/> now when on the UI thread, otherwise posts it there.</summary>
    public static void OnUiThread(Action update)
    {
        if (Dispatcher.UIThread.CheckAccess()) update();
        else Dispatcher.UIThread.Post(update);
    }

    // Passes a command through, raising CanExecuteChanged on the UI thread so a button never updates from a background thread.
    private sealed class UiThreadCommand : ICommand
    {
        private readonly ICommand _inner;

        public UiThreadCommand(ICommand inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _inner.CanExecuteChanged += (_, e) => OnUiThread(() => CanExecuteChanged?.Invoke(this, e));
        }

        public event EventHandler? CanExecuteChanged;

        public bool CanExecute(object? parameter) => _inner.CanExecute(parameter);

        public void Execute(object? parameter) => _inner.Execute(parameter);
    }

    private sealed class Observer(Action<object?> onNext) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => onNext(value);
    }
}

/// <summary>A labelled field from <see cref="FirstRunBlocks.LabelledField"/>: the panel to place, the box, and its inline error.</summary>
internal sealed class Field(string label, StackPanel panel, TextBox box, ErrorLine error)
{
    public string Label { get; } = label;

    public StackPanel Panel { get; } = panel;

    public TextBox Box { get; } = box;

    public ErrorLine Error { get; } = error;

    private IDisposable? _dangerBorder;

    /// <summary>
    /// Shows <paramref name="message"/> under the box and draws the box's border in the danger colour, or clears both when it is null
    /// or empty.
    /// </summary>
    public void SetError(string? message)
    {
        Error.Set(message);
        var failing = !string.IsNullOrEmpty(message);
        if (failing && _dangerBorder is null)
        {
            _dangerBorder = Box.Bind(TextBox.BorderBrushProperty, Box.GetResourceObservable("Bazaar.brush.color.text.danger"));
        }
        else if (!failing && _dangerBorder is not null)
        {
            _dangerBorder.Dispose();
            _dangerBorder = null;
            Box.ClearValue(TextBox.BorderBrushProperty);
        }
    }
}

/// <summary>An inline error line: hidden while it has no text.</summary>
internal sealed class ErrorLine(Grid row, TextBlock text)
{
    public Grid Row { get; } = row;

    public TextBlock Text { get; } = text;

    public void Set(string? message)
    {
        Text.Text = message ?? "";
        Row.IsVisible = !string.IsNullOrEmpty(message);
    }
}

/// <summary>A status line from <see cref="FirstRunBlocks.StatusLine"/>.</summary>
internal sealed class StatusLine(Grid row, TextBlock text, Control icon)
{
    private IBrush? _normal;
    private IBrush? _danger;
    private bool _error;

    public Grid Row { get; } = row;

    public TextBlock Text { get; } = text;

    /// <summary>Sets the sentence, and whether it reports a failure.</summary>
    public void Set(string message, bool error)
    {
        Text.Text = message;
        Row.IsVisible = message.Length > 0;
        _error = error;
        icon.IsVisible = error;
        Paint();
    }

    internal void Tone(IBrush? brush, bool danger)
    {
        if (danger) _danger = brush;
        else _normal = brush;
        Paint();
    }

    private void Paint()
    {
        var brush = _error ? _danger : _normal;
        if (brush is not null && !ReferenceEquals(Text.Foreground, brush)) Text.Foreground = brush;
    }
}

/// <summary>
/// The step indicator of a real sequence (doc 101, B7): "Step 1 of 3" as a caption over thin segments, one per step, the done and
/// current steps in the accent and the rest on the default border. Only a true sequence gets one; numbering is right there.
/// </summary>
internal sealed class StepIndicator : StackPanel
{
    /// <summary>Added to the caption's automation id to name the whole indicator.</summary>
    public const string BarSuffix = "-bar";

    private readonly TextBlock _caption;
    private readonly Border[] _fills;
    private int _current = -1;

    public StepIndicator(int count, string id)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        _caption = ThemeVisuals.Caption("");
        var segments = new Grid();
        ThemeBinding.BindLength(segments, "space.xs", gap => segments.ColumnSpacing = gap);
        _fills = new Border[count];
        for (var i = 0; i < count; i++)
        {
            segments.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var track = Segment("color.border.default");
            var fill = Segment("color.accent.default");
            _fills[i] = fill;
            var cell = new Panel { Children = { track, fill } };
            Grid.SetColumn(cell, i);
            segments.Children.Add(cell);
        }

        Children.Add(_caption);
        Children.Add(segments);
        ThemeBinding.BindLength(this, "space.sm", gap => Spacing = gap);
        // The caption carries the id, so automation reads "Step 1 of 3" as text; the whole indicator answers to the id plus "-bar".
        AutomationProperties.SetAutomationId(_caption, id);
        AutomationProperties.SetAutomationId(this, id + BarSuffix);
        Current = 0;
    }

    /// <summary>The number of steps.</summary>
    public int Count => _fills.Length;

    /// <summary>The current step, from 0. Steps before it and itself show in the accent.</summary>
    public int Current
    {
        get => _current;
        set
        {
            var clamped = Math.Clamp(value, 0, Count - 1);
            if (clamped == _current) return;
            _current = clamped;
            for (var i = 0; i < Count; i++) _fills[i].IsVisible = i <= clamped;
            _caption.Text = $"Step {clamped + 1} of {Count}";
            AutomationProperties.SetName(this, _caption.Text);
        }
    }

    /// <summary>The caption's text, such as "Step 1 of 3".</summary>
    public string Text => _caption.Text ?? "";

    private static Border Segment(string colour)
    {
        var segment = new Border { Height = ThemeVisuals.StrokeWidth, CornerRadius = new CornerRadius(ThemeVisuals.StrokeWidth / 2) };
        ThemeBinding.BindBrush(segment, Border.BackgroundProperty, colour);
        return segment;
    }
}
