using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Dashboard;

/// <summary>
/// The dashboard's body (doc 101 section 1.1, doc 100 section 4, doc 28 start screen). It leads with the decision queue, "Waiting on
/// you": one list row per item, written as a sentence with the actor's name in their hue, the actor's avatar, how long it has waited
/// and the key of the command that opens it. Calmer sections follow, each a heading with small figures beside it, a hairline and
/// sentences: "While you were away", "Agents and board", "Build health" (a state pill and a sentence) and "Usage" (machine values in
/// mono). There are no big-number tiles and no cards. The queue rows settle in once (<see cref="QueueSettle"/>); nothing else moves.
/// The queue is a keyboard list (<see cref="Selection"/>) the head registers for the panes region. Everything is built from the
/// <see cref="ThemeVisuals"/> blocks and theme tokens.
/// </summary>
public sealed class DashboardView : UserControl, Bazaar.Client.Focus.ISelectableHost
{
    /// <summary>The name of each queue row, so tests and automation can find them.</summary>
    public const string QueueRowName = "Dashboard.QueueRow";

    /// <summary>The name of each calm section's panel.</summary>
    public const string SectionName = "Dashboard.Section";

    /// <summary>The heading of the decision queue, the top band doc 100 section 4 names "Needs you".</summary>
    public const string QueueHeading = "Needs you";

    /// <summary>The queue's empty state.</summary>
    public const string QueueEmpty = "Nothing needs you right now.";

    /// <summary>The size of an actor's avatar in a queue row.</summary>
    public const double AvatarSize = 28;

    /// <summary>
    /// The room a queue row needs beside its sentence (padding, avatar, time and key). The column is the reading measure plus this, so a
    /// wide pane adds margin instead of line length (doc 101 section 1.1, "Reading measure").
    /// </summary>
    public const double RowChrome = 200;

    // The size of a kind icon inside its avatar-sized box.
    private const double _iconSize = 16;

    private readonly DashboardPaneViewModel _dashboard;
    private readonly TimeProvider _time;
    private readonly MotionSettings _motion;
    private readonly Func<Control, IFrameDriver> _driverFactory;
    private readonly QueueSelection _selection;
    private readonly StackPanel _root;
    private List<ListRow> _rows = [];
    private bool _attachedBefore;
    private bool _settleDecided;
    private Action? _stopSettle;

    /// <param name="dashboard">The dashboard model.</param>
    /// <param name="time">The clock relative times are read against; the system clock by default.</param>
    /// <param name="motion">The motion settings; <see cref="MotionHost.Settings"/> by default.</param>
    /// <param name="driverFactory">Frames for the settle; <see cref="MotionHost.DriverFor"/> by default. Tests pass a manual driver.</param>
    public DashboardView(DashboardPaneViewModel dashboard, TimeProvider? time = null, MotionSettings? motion = null, Func<Control, IFrameDriver>? driverFactory = null)
    {
        ArgumentNullException.ThrowIfNull(dashboard);
        _dashboard = dashboard;
        _time = time ?? TimeProvider.System;
        _motion = motion ?? MotionHost.Settings;
        _driverFactory = driverFactory ?? MotionHost.DriverFor;
        _selection = new QueueSelection(dashboard);
        _root = new StackPanel();
        ThemeBinding.BindLength(_root, "space.xxl", gap => _root.Spacing = gap);
        // One column as wide as the pane up to the reading measure plus the row chrome, held at the left edge: a wide pane adds
        // margin on the right, a narrow one narrows the column, and every section shares the same width whatever its content.
        var column = new ColumnDefinition(1, GridUnitType.Star);
        ThemeBinding.BindLength(_root, "font.size.body", size => column.MaxWidth = ThemeVisuals.ReadingMeasure(size) + RowChrome);
        var frame = new Grid { ColumnDefinitions = { column } };
        frame.Children.Add(_root);
        Content = frame;
        Digest = Build();

        AttachedToVisualTree += (_, _) =>
        {
            dashboard.ItemChanged += OnItemChanged;
            // Figures that moved while the view was out of the window (another tab) show when it comes back.
            if (_attachedBefore) Digest = Build();
            _attachedBefore = true;
            Settle();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            dashboard.ItemChanged -= OnItemChanged;
            // A settle cut short by leaving the window never leaves a row hidden.
            _stopSettle?.Invoke();
            _stopSettle = null;
        };
    }

    /// <summary>
    /// The decision queue as a keyboard list (<c>j</c>/<c>k</c>/<c>Enter</c>). The head registers it with its region map for the panes
    /// region while the dashboard tab is active.
    /// </summary>
    public QueueSelection Selection => _selection;

    /// <inheritdoc />
    Bazaar.Client.Focus.ISelectable? Bazaar.Client.Focus.ISelectableHost.Selection => _selection;

    /// <summary>The column every section sits in.</summary>
    public StackPanel Column => _root;

    /// <summary>What the view shows now.</summary>
    public DashboardDigest Digest { get; private set; }

    /// <summary>The queue rows, in order.</summary>
    public IReadOnlyList<ListRow> QueueRows => _rows;

    /// <summary>True once the settle played on this view.</summary>
    public bool SettlePlayed { get; private set; }

    // The first time the view is in a window with a queue, the rows settle in, once per run.
    private void Settle()
    {
        if (_settleDecided || _rows.Count == 0 || !IsAttachedToVisualTree()) return;
        _settleDecided = true;
        if (!QueueSettle.Claim()) return;
        _stopSettle = QueueSettle.Play(_rows, _motion, _driverFactory(this));
        SettlePlayed = _stopSettle is not null;
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;

    // A queue that first appears with a figure change still gets its one settle.
    private void OnItemChanged(object? sender, DashboardItemChanged e)
    {
        Digest = Build();
        Settle();
    }

    private DashboardDigest Build()
    {
        var digest = DashboardDigest.From(_dashboard, _time.GetUtcNow(), ThemeVisuals.RelativeTime);
        _root.Children.Clear();
        _root.Children.Add(QueueSection(digest));
        foreach (var section in digest.Sections)
        {
            _root.Children.Add(CalmSection(section));
        }

        return digest;
    }

    private StackPanel QueueSection(DashboardDigest digest)
    {
        var section = Section(QueueHeading, digest.QueueCount > 0 ? [digest.QueueCount.ToString(System.Globalization.CultureInfo.InvariantCulture)] : []);
        var rows = new List<(WaitingItem, ListRow)>();
        if (digest.Queue.Count == 0)
        {
            var empty = ThemeVisuals.EmptyState(QueueEmpty, "topgc", "open the latest chat");
            ThemeBinding.BindLength(empty, "space.sm", pad => empty.Margin = new Thickness(0, pad, 0, 0));
            section.Children.Add(empty);
            if (digest.Sections.Count == 0)
            {
                var later = ThemeVisuals.Muted("Unread chats, agents and the board, build health and usage appear here as the server reports them.", small: true);
                ThemeBinding.BindLength(later, "space.md", pad => later.Margin = new Thickness(0, pad, 0, 0));
                section.Children.Add(later);
            }
        }
        else
        {
            var list = new StackPanel();
            // The time and key columns line up down the queue.
            Grid.SetIsSharedSizeScope(list, true);
            foreach (var item in digest.Queue)
            {
                if (rows.Count > 0) list.Children.Add(Hairline());
                var row = QueueRow(item, rows.Count);
                rows.Add((item, row));
                list.Children.Add(row);
            }

            section.Children.Add(list);
        }

        _rows = rows.Select(r => r.Item2).ToList();
        _selection.Reset(rows);
        return section;
    }

    private ListRow QueueRow(WaitingItem item, int index)
    {
        Control leading = item.Actor is { } actor ? ThemeVisuals.Avatar(actor, item.Hue, AvatarSize, item.IsAgent) : KindIcon(item.Kind);
        var trailing = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "DashboardQueueTime" },
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "DashboardQueueKeys" },
            },
        };
        ThemeBinding.BindLength(trailing, "space.md", gap => trailing.ColumnSpacing = gap);
        if (item.At is { } at)
        {
            var age = ThemeVisuals.Caption(ThemeVisuals.RelativeTime(at, _time.GetUtcNow()));
            age.HorizontalAlignment = HorizontalAlignment.Right;
            age.VerticalAlignment = VerticalAlignment.Center;
            trailing.Children.Add(age);
        }

        if (item.Keys is { } keys)
        {
            var chip = ThemeVisuals.KeyChip(keys);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(chip, 1);
            trailing.Children.Add(chip);
        }

        var row = ThemeVisuals.ListRow(item.Sentence, null, leading, trailing);
        row.Name = QueueRowName;
        row.Cursor = new Cursor(StandardCursorType.Hand);
        if (item.Actor is { } name)
        {
            // The actor's name in their hue, the rest of the sentence in the row's own text colour.
            row.TitleText.Text = null;
            row.TitleText.Inlines!.Add(ThemeVisuals.MemberRun(name, item.Hue));
            row.TitleText.Inlines.Add(new Run(" " + item.Predicate));
        }

        row.Tapped += (_, _) =>
        {
            _selection.Select(index);
            _selection.Activate();
        };
        return row;
    }

    private static StackPanel CalmSection(DigestSection digest)
    {
        var section = Section(digest.Title, digest.Figures);
        section.Name = SectionName;
        var body = new StackPanel();
        ThemeBinding.BindLength(body, "space.sm", gap => body.Spacing = gap);
        ThemeBinding.BindLength(body, "space.xs", pad => body.Margin = new Thickness(0, pad, 0, 0));
        foreach (var line in digest.Lines)
        {
            body.Children.Add(ThemeVisuals.Sentence(line.Actor, line.Hue, line.Text));
        }

        for (var i = 0; i < digest.Sentences.Count; i++)
        {
            // Summaries from counts sit in the secondary colour, under the sentences that name people.
            var sentence = Sentence(digest.Sentences[i]);
            ThemeBinding.BindBrush(sentence, TextBlock.ForegroundProperty, "color.text.secondary");
            if (i == 0 && digest.Health is { } state)
            {
                var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                ThemeBinding.BindLength(line, "space.sm", gap => line.ColumnSpacing = gap);
                line.Children.Add(ThemeVisuals.StatePill(digest.HealthWord ?? state.ToString(), Pill(state)));
                sentence.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(sentence, 1);
                line.Children.Add(sentence);
                body.Children.Add(line);
                continue;
            }

            body.Children.Add(sentence);
        }

        if (digest.Rows is { Count: > 0 } rows) body.Children.Add(Figures(rows));
        section.Children.Add(body);
        return section;
    }

    // A heading with its small figures beside it, then a hairline.
    private static StackPanel Section(string title, IReadOnlyList<string> figures)
    {
        var heading = new StackPanel { Orientation = Orientation.Horizontal };
        ThemeBinding.BindLength(heading, "space.md", gap => heading.Spacing = gap);
        var text = ThemeVisuals.Heading(title);
        text.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(text);
        foreach (var figure in figures)
        {
            var caption = ThemeVisuals.Caption(figure);
            caption.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(caption);
        }

        var section = new StackPanel();
        ThemeBinding.BindLength(section, "space.sm", gap => section.Spacing = gap);
        section.Children.Add(heading);
        section.Children.Add(Hairline());
        return section;
    }

    private static Border Hairline()
    {
        var line = new Border { Height = 1 };
        ThemeBinding.BindBrush(line, Border.BackgroundProperty, "color.border.subtle");
        return line;
    }

    // Body text; a machine value is a mono run at the mono size.
    private static TextBlock Sentence(Phrase phrase)
    {
        var block = ThemeVisuals.Body(phrase.Text);
        if (phrase.Pieces.All(p => !p.IsMachineValue)) return block;
        block.Text = null;
        foreach (var piece in phrase.Pieces)
        {
            var run = new Run(piece.Text);
            if (piece.IsMachineValue)
            {
                run.Bind(TextElement.FontFamilyProperty, run.GetResourceObservable("Bazaar.font.family.mono"));
                run.Bind(TextElement.FontSizeProperty, run.GetResourceObservable("Bazaar.font.size.mono"));
            }

            block.Inlines!.Add(run);
        }

        return block;
    }

    // A section the dashboard does not know: its labels and figures as they came, label on the left.
    private static Grid Figures(IReadOnlyList<DashboardItem> items)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto") };
        ThemeBinding.BindLength(grid, "space.xl", gap => grid.ColumnSpacing = gap);
        ThemeBinding.BindLength(grid, "space.xs", gap => grid.RowSpacing = gap);
        for (var i = 0; i < items.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = ThemeVisuals.Muted(items[i].Label);
            var value = ThemeVisuals.Body(items[i].Value);
            Grid.SetRow(label, i);
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }

        return grid;
    }

    private static Border KindIcon(WaitingKind kind)
    {
        var icon = new BazaarIcon
        {
            Kind = kind switch
            {
                WaitingKind.Approval or WaitingKind.Decision => IconKind.Approval,
                WaitingKind.Account => IconKind.User,
                WaitingKind.Review => IconKind.PullRequest,
                WaitingKind.Card => IconKind.Board,
                WaitingKind.Ward => IconKind.Alert,
                WaitingKind.Mention => IconKind.Bell,
                _ => IconKind.Inbox,
            },
            Size = _iconSize,
            IsDecorative = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.secondary");
        return new Border { Width = AvatarSize, Height = AvatarSize, Child = icon };
    }

    private static PillState Pill(HealthState state) => state switch
    {
        HealthState.Healthy => PillState.Healthy,
        HealthState.Warning => PillState.Degraded,
        _ => PillState.Unobserved,
    };
}
