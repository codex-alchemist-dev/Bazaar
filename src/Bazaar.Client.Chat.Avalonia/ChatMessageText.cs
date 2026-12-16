using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Chat;

/// <summary>
/// A message body (docs/design/100 section 4, Messages; doc 101 section 1.1): body text in the UI face, wrapped and capped at the reading
/// measure (about 72 characters). A mention the server recorded is a chip: the accent-subtle fill when it names the reader, a neutral fill
/// for anyone else. Code spans (between backticks) and machine ids are set in mono. An edited message ends with the caption "edited",
/// which opens the message's versions (<see cref="EditedTapped"/>). Plain text with none of these is set as <see cref="TextBlock.Text"/>.
/// </summary>
public sealed class ChatMessageText : TextBlock
{
    /// <summary>The runs to draw.</summary>
    public static readonly StyledProperty<IReadOnlyList<ChatTextSegment>?> SegmentsProperty =
        AvaloniaProperty.Register<ChatMessageText, IReadOnlyList<ChatTextSegment>?>(nameof(Segments));

    /// <summary>The plain text of the message, shown whole when no run is a mention.</summary>
    public static readonly StyledProperty<string?> BodyProperty = AvaloniaProperty.Register<ChatMessageText, string?>(nameof(Body));

    /// <summary>The reader's display name; a mention of it takes the accent-subtle chip.</summary>
    public static readonly StyledProperty<string?> ReaderNameProperty = AvaloniaProperty.Register<ChatMessageText, string?>(nameof(ReaderName));

    /// <summary>True when the message has more than one version; the text then ends with the "edited" caption.</summary>
    public static readonly StyledProperty<bool> EditedProperty = AvaloniaProperty.Register<ChatMessageText, bool>(nameof(Edited));

    /// <summary>The words of the edited marker.</summary>
    public const string EditedWord = "edited";

    // The neutral fill of a code span or another person's mention. The pressed step is the one neutral tone that stands off the base,
    // the pane surface and the raised own-message fill in every bundled theme (Paper's overlay is white, the same as its raised step).
    internal const string NeutralFill = "color.state.pressed";

    private bool _building;
    private readonly List<IDisposable> _runSizes = [];

    static ChatMessageText()
    {
        SegmentsProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
        BodyProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
        ReaderNameProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
        EditedProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
    }

    public ChatMessageText()
    {
        TextWrapping = TextWrapping.Wrap;
        HorizontalAlignment = HorizontalAlignment.Left;
        ChatVisuals.BindFamily(this, "font.family.ui");
        // The body size and, in the phone shell, the phone body size on its 22 line (doc 101 section 6.1).
        ChatType.Size(this, ChatTypeRole.Body);
        ChatType.Lines(this);
        ThemeBinding.BindBrush(this, ForegroundProperty, "color.text.primary");
        MaxWidth = ThemeVisuals.ReadingMeasure(FontSize);
    }

    /// <summary>Raised when the person clicks the "edited" caption; the argument is the marker, to place the versions next to it.</summary>
    public event EventHandler<Control>? EditedTapped;

    /// <summary>The plain text of the message.</summary>
    public string? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>The plain and mention runs of the message.</summary>
    public IReadOnlyList<ChatTextSegment>? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <inheritdoc cref="ReaderNameProperty"/>
    public string? ReaderName
    {
        get => GetValue(ReaderNameProperty);
        set => SetValue(ReaderNameProperty, value);
    }

    /// <inheritdoc cref="EditedProperty"/>
    public bool Edited
    {
        get => GetValue(EditedProperty);
        set => SetValue(EditedProperty, value);
    }

    /// <summary>The mention chips as drawn, in order, for tests.</summary>
    public IReadOnlyList<Border> MentionChips { get; private set; } = [];

    /// <summary>The "edited" caption, or null when the message was not edited.</summary>
    public TextBlock? EditedMarker { get; private set; }

    /// <summary>The caption's tap target: the caption's own size on the desktop, at least 48 dp square on the phone; null when not edited.</summary>
    public ChatTouchTarget? EditedTarget { get; private set; }

    /// <summary>True when <paramref name="mention"/> (an <c>@name</c> run) names <paramref name="reader"/>, ignoring case.</summary>
    public static bool NamesReader(string mention, string? reader) =>
        !string.IsNullOrWhiteSpace(reader)
        && string.Equals(mention.Trim().TrimStart('@'), reader.Trim(), StringComparison.OrdinalIgnoreCase);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty) MaxWidth = ThemeVisuals.ReadingMeasure(FontSize);

        // The "edited" caption's 48 dp phone target spills past the line it sits on; a text block clips, which would cut the spill off
        // from touches. The text wraps and has no height cap, so nothing it draws lies outside it either way.
        else if (change.Property == ThemeVisuals.IsPhoneProperty)
        {
            if (ThemeVisuals.GetIsPhone(this)) ClipToBounds = false;
            else ClearValue(ClipToBoundsProperty);
        }
    }

    private void Rebuild()
    {
        if (_building) return;
        _building = true;
        try
        {
            var runs = Segments is { Count: > 0 } segments ? segments : [new ChatTextSegment(Body ?? string.Empty, false)];
            var pieces = runs.Select(r => (r.IsMention, Inlines: r.IsMention ? [] : ChatInlines.Split(r.Text), r.Text)).ToList();
            bool plain = !Edited && pieces.All(p => !p.IsMention && p.Inlines.All(i => i.Kind == ChatInlineKind.Text));
            MentionChips = [];
            EditedMarker = null;
            EditedTarget = null;
            foreach (var size in _runSizes) size.Dispose();
            _runSizes.Clear();
            if (plain)
            {
                Inlines?.Clear();
                Text = Body;
                return;
            }

            Text = null;
            Inlines ??= [];
            Inlines.Clear();
            var chips = new List<Border>();
            foreach (var (isMention, inlines, text) in pieces)
            {
                if (isMention)
                {
                    var chip = MentionChip(text, NamesReader(text, ReaderName));
                    chips.Add(chip);
                    Inlines.Add(new InlineUIContainer(chip) { BaselineAlignment = BaselineAlignment.TextBottom });
                    continue;
                }

                foreach (ChatInline inline in inlines) Inlines.Add(Piece(inline));
            }

            MentionChips = chips;
            if (Edited)
            {
                (EditedMarker, EditedTarget) = Marker();
                Inlines.Add(new Run(" "));
                Inlines.Add(new InlineUIContainer(EditedTarget) { BaselineAlignment = BaselineAlignment.TextBottom });
            }
        }
        finally
        {
            _building = false;
        }
    }

    // Words stay in the body face; code and ids go to mono at the mono size (on the phone, the message's own phone body size), code on
    // the neutral fill so it reads as a span.
    private Run Piece(ChatInline inline)
    {
        var run = new Run(inline.Text);
        if (inline.Kind == ChatInlineKind.Text) return run;
        run.Bind(TextElement.FontFamilyProperty, this.GetResourceObservable("Bazaar.font.family.mono"));
        _runSizes.Add(ChatType.Bind(this, ChatTypeRole.InlineMono, size => run.FontSize = size));
        if (inline.Kind == ChatInlineKind.Code) run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("Bazaar.brush." + NeutralFill));
        return run;
    }

    // A mention chip: the name in primary text, medium weight, on accent-subtle for the reader and the neutral fill for others.
    private static Border MentionChip(string text, bool reader)
    {
        var label = new TextBlock { Text = text, FontWeight = FontWeight.Medium };
        ChatVisuals.BindFamily(label, "font.family.ui");
        ChatType.Size(label, ChatTypeRole.Body);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.primary");
        var chip = new Border { Child = label, Tag = reader ? "reader" : "other" };
        ThemeBinding.BindBrush(chip, Border.BackgroundProperty, reader ? "color.accent.subtle" : NeutralFill);
        ThemeBinding.BindRadius(chip, "radius.sm");
        ThemeBinding.BindLength(chip, "space.xs", x => chip.Padding = new Thickness(x, 0));
        AutomationProperties.SetName(chip, reader ? "Mentions you: " + text : "Mention: " + text);
        return chip;
    }

    // The caption in its tap target. The target takes the caption's place in the line, so the line keeps its height; on the phone it
    // answers touches over 48 dp around the caption (doc 101 section 6.1 Targets). A tap on the caption bubbles to the target.
    private (TextBlock Marker, ChatTouchTarget Target) Marker()
    {
        var marker = ChatVisuals.Caption(EditedWord);
        marker.TextWrapping = TextWrapping.NoWrap;
        marker.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(marker, "Show the earlier versions");
        var target = new ChatTouchTarget(marker);
        AutomationProperties.SetName(marker, "Edited. Show the earlier versions");
        target.Tapped += (_, e) =>
        {
            e.Handled = true;
            EditedTapped?.Invoke(this, marker);
        };
        return (marker, target);
    }
}
