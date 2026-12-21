using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Bazaar.Client.Focus;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.RyuseiFuda.Orrery;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.RyuseiFuda.Panes;

/// <summary>
/// The RyuseiFuda board (doc 100 section 4 "Board", doc 101 section 1.1): the five lanes side by side on the base colour, each with its
/// name, its card count and a 2 px stripe in the lane's hue, and the cards as compact raised cards. A card's left stripe takes its
/// owner's hue (colour belongs to people; an unowned card is neutral) and its meta row shows the owner's avatar, the card's age, a
/// Blocked pill, the attachment count and the pull request. The board is the panes region's keyboard list: register
/// <see cref="Selection"/> with the head's region map for <see cref="FocusRegion.Panes"/>, and <c>j</c>/<c>k</c> walk the cards in
/// reading order (down a lane, then on to the next lane); the selected card shows the focus ring and is kept in view.
/// </summary>
public sealed class KanbanBoardView : Border, ISelectableHost
{
    /// <summary>A lane's width: a card title of a few words fits on two lines, and four lanes show beside the chat at 1500 px.</summary>
    public const double LaneWidth = 280;

    /// <summary>The width of a card's owner stripe (doc 100 section 4).</summary>
    public const double CardStripeWidth = 3;

    /// <summary>The automation name and style class of a card's focus ring.</summary>
    public const string RingName = "CardRing";

    /// <summary>The style class of a card's owner stripe.</summary>
    public const string StripeClass = "card-stripe";

    /// <summary>The style class of a lane's card count.</summary>
    public const string LaneCountClass = "lane-count";

    /// <summary>The caption an empty lane shows.</summary>
    public const string EmptyLaneText = "No cards";

    /// <summary>The purpose line an empty board shows above its lanes.</summary>
    public const string EmptyBoardText = "Cards on this board appear here, each in the lane of its state.";

    // One hue per lane (doc 93 "Colour": the hue family colours Kanban columns), picked so neighbours differ: Backlog blue, Ready cyan,
    // In progress amber, Review violet, Done green. A board with more lanes wraps around the list.
    private static readonly int[] _laneHues = [7, 4, 3, 2, 1];

    // The owner avatar in a card's meta row, and the meta glyphs beside it.
    private const double _avatarSize = 24;
    private const double _glyphSize = 14;

    private readonly KanbanBoardSelection _selection;

    /// <summary>Builds the board for <paramref name="kanban"/>.</summary>
    public KanbanBoardView(KanbanPaneViewModel kanban)
    {
        ArgumentNullException.ThrowIfNull(kanban);
        _selection = new KanbanBoardSelection();
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.background.base");

        var now = kanban.Clock.GetUtcNow();
        var lanes = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        ThemeBinding.BindLength(lanes, "space.md", gap => lanes.Spacing = gap);
        for (var index = 0; index < kanban.Columns.Count; index++)
        {
            lanes.Children.Add(Lane(kanban, kanban.Columns[index], index, _laneHues[index % _laneHues.Length], now));
        }

        var content = new StackPanel();
        ThemeBinding.BindLength(content, "space.xl", gap => content.Spacing = gap);
        if (kanban.Columns.All(column => column.Cards.Count == 0))
        {
            content.Children.Add(ThemeVisuals.EmptyState(EmptyBoardText, PinMnemonic(), "pin a chat message as the first card"));
        }

        content.Children.Add(lanes);
        var padded = new Border { Child = content };
        ThemeBinding.BindLength(padded, "space.lg", pad => padded.Padding = new Thickness(pad));

        Scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false,
            Content = padded,
        };
        Child = Scroll;
        AutomationProperties.SetName(this, "Board");
    }

    /// <summary>The board's cards as the panes region's keyboard list. The head registers it with its region map.</summary>
    public ISelectable Selection => _selection;

    /// <summary>The same list with the board's own extras: the selected card's id, lane moves and the activation event.</summary>
    public KanbanBoardSelection Cards => _selection;

    /// <summary>The scroll viewer that holds the lanes; it scrolls sideways when the lanes are wider than the pane.</summary>
    public ScrollViewer Scroll { get; }

    /// <summary>The board inside a pane view (the registry puts the title above it), or null when <paramref name="paneView"/> holds none.</summary>
    public static KanbanBoardView? Find(Control paneView)
    {
        ArgumentNullException.ThrowIfNull(paneView);
        return paneView as KanbanBoardView ?? paneView.GetLogicalDescendants().OfType<KanbanBoardView>().FirstOrDefault();
    }

    /// <summary>
    /// A card's age in short words, as the board shows it (doc 100 section 4: "3 h"): "now" under a minute, then minutes, hours and
    /// days. A time ahead of <paramref name="now"/> (clock skew) reads "now".
    /// </summary>
    public static string Age(DateTimeOffset createdAt, DateTimeOffset now)
    {
        var age = now - createdAt;
        return age switch
        {
            { TotalMinutes: < 1 } => "now",
            { TotalHours: < 1 } => ((int)age.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " min",
            { TotalDays: < 1 } => ((int)age.TotalHours).ToString(CultureInfo.InvariantCulture) + " h",
            _ => ((int)age.TotalDays).ToString(CultureInfo.InvariantCulture) + " d",
        };
    }

    // The mnemonic of the command that adds a card (pin a chat message), so the empty board names the real key.
    private static string? PinMnemonic() =>
        KanbanBoardCommandsPaneModule.Commands.FirstOrDefault(c => c.Id == KanbanBoardCommandsPaneModule.PinCommandId)?.Mnemonic;

    // A lane: the name with its count beside it, the hue stripe under them, then the cards. No lane card: the lane is the base colour.
    private StackPanel Lane(KanbanPaneViewModel kanban, KanbanColumn column, int laneIndex, int hue, DateTimeOffset now)
    {
        var name = ThemeVisuals.Heading(column.Name);
        name.TextWrapping = TextWrapping.NoWrap;
        name.VerticalAlignment = VerticalAlignment.Center;
        var count = ThemeVisuals.Caption(column.Cards.Count.ToString(CultureInfo.InvariantCulture));
        count.Classes.Add(LaneCountClass);
        count.TextWrapping = TextWrapping.NoWrap;
        count.VerticalAlignment = VerticalAlignment.Center;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, count } };
        ThemeBinding.BindLength(header, "space.sm", gap => header.Spacing = gap);
        AutomationProperties.SetName(header, $"{column.Name}, {column.Cards.Count} {(column.Cards.Count == 1 ? "card" : "cards")}");

        var stripe = new Border { Height = ThemeVisuals.StrokeWidth, CornerRadius = new CornerRadius(ThemeVisuals.StrokeWidth / 2) };
        ThemeBinding.BindBrush(stripe, BackgroundProperty, ThemeVisuals.HueToken(hue));
        ThemeBinding.BindLength(stripe, "space.sm", gap => stripe.Margin = new Thickness(0, gap, 0, 0));

        var cards = new StackPanel();
        ThemeBinding.BindLength(cards, "space.sm", gap => cards.Spacing = gap);
        ThemeBinding.BindLength(cards, "space.md", gap => cards.Margin = new Thickness(0, gap, 0, 0));
        if (column.Cards.Count == 0)
        {
            cards.Children.Add(ThemeVisuals.Caption(EmptyLaneText));
        }

        for (var row = 0; row < column.Cards.Count; row++)
        {
            cards.Children.Add(Card(kanban, column.Cards[row], laneIndex, row, now));
        }

        return new StackPanel { Width = LaneWidth, Children = { header, stripe, cards } };
    }

    // A card: the owner stripe down its left edge, the title (two lines at most), its trigger chips, then the meta row. The focus ring
    // sits over the card, outside its edge by the ring offset, so selecting a card never moves the layout.
    private Panel Card(KanbanPaneViewModel kanban, KanbanCard card, int laneIndex, int row, DateTimeOffset now)
    {
        var title = ThemeVisuals.Body(card.Title);
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.FontWeight = FontWeight.Medium;

        var content = new StackPanel { Children = { title } };
        ThemeBinding.BindLength(content, "space.sm", gap => content.Spacing = gap);
        ThemeBinding.BindLength(content, "space.md", pad => content.Margin = new Thickness(pad));
        foreach (var chip in kanban.ChipsFor(card.Id))
        {
            content.Children.Add(TriggerChip(chip));
        }

        if (Meta(card, now) is { } meta)
        {
            content.Children.Add(meta);
        }

        var stripe = new Border { Width = CardStripeWidth, Classes = { StripeClass } };
        ThemeBinding.BindBrush(stripe, BackgroundProperty, card.Owner is { } owner ? ThemeVisuals.HueToken(owner.Hue) : "color.border.strong");
        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(stripe, Dock.Left);
        layout.Children.Add(stripe);
        layout.Children.Add(content);

        var face = ThemeVisuals.RaisedCard(layout);
        // The compact card: the stripe runs flush down the left edge, so the content carries the padding and the card clips to its radius.
        face.Padding = default;
        face.PropertyChanged += (_, e) =>
        {
            if (e.Property == PaddingProperty && face.Padding != default) face.Padding = default;
        };
        face.ClipToBounds = true;
        face.Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(face, CardName(card));

        var ring = new Border { Name = RingName, Classes = { RingName }, IsHitTestVisible = false, IsVisible = false };
        ThemeBinding.BindBrush(ring, BorderBrushProperty, "color.focus.ring");
        double ringWidth = ThemeVisuals.StrokeWidth, ringOffset = ThemeVisuals.StrokeWidth, cardRadius = 0;
        void PlaceRing()
        {
            ring.BorderThickness = new Thickness(ringWidth);
            ring.Margin = new Thickness(-(ringWidth + ringOffset));
            ring.CornerRadius = new CornerRadius(cardRadius + ringWidth + ringOffset);
        }

        ThemeBinding.BindLength(ring, "focus.ring.width", w => { ringWidth = w; PlaceRing(); });
        ThemeBinding.BindLength(ring, "focus.ring.offset", o => { ringOffset = o; PlaceRing(); });
        ThemeBinding.BindLength(ring, "radius.md", r => { cardRadius = r; PlaceRing(); });
        PlaceRing();

        var host = new Panel { Children = { face, ring } };
        var index = _selection.Add(card.Id, laneIndex, row, host, ring);
        face.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(face).Properties.IsLeftButtonPressed) _selection.Select(index);
        };
        return host;
    }

    // The meta row: owner avatar, age and Blocked pill on the left; attachments and the pull request on the right. Null when the card has
    // none of them.
    private static DockPanel? Meta(KanbanCard card, DateTimeOffset now)
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(left, "space.sm", gap => left.Spacing = gap);
        // The avatar needs the owner's name for its initials; an owner the model does not name still shows in the stripe's hue.
        if (card.Owner is { Name: { } ownerName } owner)
        {
            left.Children.Add(ThemeVisuals.Avatar(ownerName, owner.Hue, _avatarSize, isAgent: true));
        }

        if (card.CreatedAt is { } created)
        {
            var age = ThemeVisuals.Caption(Age(created, now));
            age.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(age, "Age " + age.Text);
            left.Children.Add(age);
        }

        if (card.IsBlocked)
        {
            left.Children.Add(ThemeVisuals.StatePill("Blocked", PillState.Failing));
        }

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(right, "space.md", gap => right.Spacing = gap);
        if (card.AttachmentCount > 0)
        {
            var attachments = Glyph(IconKind.Attach, "color.text.muted", ThemeVisuals.Caption(card.AttachmentCount.ToString(CultureInfo.InvariantCulture)));
            AutomationProperties.SetName(attachments, card.AttachmentCount == 1 ? "1 attachment" : $"{card.AttachmentCount} attachments");
            right.Children.Add(attachments);
        }

        if (card.PullRequest is { } pr)
        {
            var number = SmallMono("#" + pr.Number.ToString(CultureInfo.InvariantCulture));
            var pull = Glyph(IconKind.PullRequest, PullRequestColour(pr.State), number);
            var words = $"Pull request #{pr.Number.ToString(CultureInfo.InvariantCulture)} is {pr.State}";
            AutomationProperties.SetName(pull, words);
            ToolTip.SetTip(pull, words);
            right.Children.Add(pull);
        }

        if (left.Children.Count == 0 && right.Children.Count == 0)
        {
            return null;
        }

        var meta = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        meta.Children.Add(left);
        meta.Children.Add(right);
        return meta;
    }

    // A glyph and the figure beside it, such as the attachment count.
    private static StackPanel Glyph(IconKind kind, string colourToken, TextBlock figure)
    {
        var icon = new BazaarIcon { Kind = kind, Size = _glyphSize, IsDecorative = true, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, colourToken);
        figure.VerticalAlignment = VerticalAlignment.Center;
        var glyph = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, figure } };
        ThemeBinding.BindLength(glyph, "space.xs", gap => glyph.Spacing = gap);
        return glyph;
    }

    // The pull request glyph's colour by state. The state's word is the glyph's tooltip and accessible name, so colour is not the only cue.
    private static string PullRequestColour(string state) => state switch
    {
        "open" => "color.health.healthy.background",
        "merged" => "color.health.frozen.background",
        "closed" => "color.health.failing.background",
        _ => "color.text.muted",
    };

    // A machine value (a pull request number) in mono at the caption size and the muted colour, so it sits quietly in the meta row.
    // ThemeVisuals.Mono is the primary-text mono for values that lead; this is its quiet meta-row variant.
    private static TextBlock SmallMono(string text)
    {
        var block = new TextBlock { Text = text, FontSize = ThemeVisuals.CaptionSize, TextWrapping = TextWrapping.NoWrap };
        block.Bind(TextBlock.FontFamilyProperty, block.GetResourceObservable("Bazaar.font.family.mono"));
        ThemeBinding.BindLength(block, "font.size.caption", size => block.FontSize = size);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.muted");
        return block;
    }

    /// <summary>
    /// A read-only trigger chip on a card (doc 38, layer 1): a clock glyph, then kind, state and next fire on one line and the purpose
    /// below. Plain lines inside the card, not a box: no card inside a card.
    /// </summary>
    private static DockPanel TriggerChip(RyuseiTaskChip chip)
    {
        var status = new TextBlock { Text = RyuseiChipRules.Status(chip), FontSize = ThemeVisuals.LabelSize, TextWrapping = TextWrapping.Wrap };
        ThemeBinding.BindLength(status, "font.size.label", size => status.FontSize = size);
        ThemeBinding.BindBrush(status, TextBlock.ForegroundProperty, "color.text.secondary");
        var purpose = ThemeVisuals.Caption(RyuseiChipRules.Purpose(chip));

        var icon = new BazaarIcon { Kind = IconKind.Clock, Size = _glyphSize, IsDecorative = true, VerticalAlignment = VerticalAlignment.Top };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.muted");
        ThemeBinding.BindLength(icon, "space.sm", gap => icon.Margin = new Thickness(0, 0, gap, 0));
        DockPanel.SetDock(icon, Dock.Left);
        return new DockPanel { Children = { icon, new StackPanel { Children = { status, purpose } } } };
    }

    // What a screen reader says for a card: the title, then blocked and the owner when they apply.
    private static string CardName(KanbanCard card)
    {
        var name = card.Title;
        if (card.IsBlocked) name += ", blocked";
        if (card.Owner is { } owner) name += ", owned by " + (owner.Name ?? "an agent");
        return name;
    }
}

/// <summary>
/// The board's cards as one keyboard list in reading order: down the first lane, then down the next (doc 100 section 3.3). The head drives
/// it through the region map (<c>j</c>, <c>k</c>, <c>gg</c>, <c>G</c>, <c>Enter</c>); <see cref="MoveLane"/> moves sideways to the
/// neighbouring lane that has cards, for a key the head binds to it. The selected card shows its focus ring and is brought into view.
/// </summary>
public sealed class KanbanBoardSelection : ISelectable
{
    private readonly List<Entry> _entries = [];
    private int _selected = -1;

    /// <inheritdoc />
    public int Count => _entries.Count;

    /// <inheritdoc />
    public int Selected => _selected;

    /// <summary>The selected card's id, or null when nothing is selected.</summary>
    public Guid? SelectedCardId => _selected >= 0 ? _entries[_selected].CardId : null;

    /// <summary>The selected card's lane (0 is Backlog), or -1 when nothing is selected.</summary>
    public int SelectedLane => _selected >= 0 ? _entries[_selected].Lane : -1;

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>The index of the card with <paramref name="cardId"/> in reading order, or -1 when the board does not show it.</summary>
    public int IndexOf(Guid cardId) => _entries.FindIndex(entry => entry.CardId == cardId);

    /// <summary>Raised by <see cref="Activate"/> with the selected card's id.</summary>
    public event EventHandler<Guid>? Activated;

    /// <inheritdoc />
    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        if (_selected >= 0) _entries[_selected].Ring.IsVisible = false;
        _selected = index;
        var entry = _entries[index];
        entry.Ring.IsVisible = true;
        entry.Host.BringIntoView();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Activate()
    {
        if (SelectedCardId is { } id) Activated?.Invoke(this, id);
    }

    /// <summary>
    /// Moves the selection <paramref name="delta"/> lanes sideways (negative is left), skipping lanes with no cards, and keeps the row as
    /// far as the target lane allows. With nothing selected it selects the first card. Returns false when there is no lane to move to.
    /// </summary>
    public bool MoveLane(int delta)
    {
        if (Count == 0 || delta == 0) return false;
        if (_selected < 0)
        {
            Select(0);
            return true;
        }

        var current = _entries[_selected];
        var lanes = _entries.Select(e => e.Lane).Distinct().Order().ToList();
        var position = lanes.IndexOf(current.Lane) + delta;
        if (position < 0 || position >= lanes.Count) return false;
        var target = lanes[position];
        var inLane = _entries.Select((entry, index) => (entry, index)).Where(p => p.entry.Lane == target).ToList();
        Select(inLane[Math.Min(current.Row, inLane.Count - 1)].index);
        return true;
    }

    // Adds a card in reading order and returns its index. The view adds lanes left to right and cards top to bottom.
    internal int Add(Guid cardId, int lane, int row, Control host, Border ring)
    {
        _entries.Add(new Entry(cardId, lane, row, host, ring));
        return _entries.Count - 1;
    }

    private sealed record Entry(Guid CardId, int Lane, int Row, Control Host, Border Ring);
}
