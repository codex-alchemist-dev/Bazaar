using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>
/// A message body: wrapped text where each mention run (<c>@name</c> the server recorded) is bold in the accent colour
/// (docs/design/01 "Mentions"). With no runs it shows <see cref="Text"/> as plain text.
/// </summary>
public sealed class ChatMessageText : TextBlock
{
    /// <summary>The runs to draw.</summary>
    public static readonly StyledProperty<IReadOnlyList<ChatTextSegment>?> SegmentsProperty =
        AvaloniaProperty.Register<ChatMessageText, IReadOnlyList<ChatTextSegment>?>(nameof(Segments));

    /// <summary>The plain text of the message, shown whole when no run is a mention.</summary>
    public static readonly StyledProperty<string?> BodyProperty = AvaloniaProperty.Register<ChatMessageText, string?>(nameof(Body));

    static ChatMessageText()
    {
        SegmentsProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
        BodyProperty.Changed.AddClassHandler<ChatMessageText>((view, _) => view.Rebuild());
    }

    public ChatMessageText() => TextWrapping = TextWrapping.Wrap;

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

    // Runs replace the plain body only when a mention is in them.
    private bool _building;

    private void Rebuild()
    {
        if (_building) return;
        _building = true;
        try
        {
            var runs = Segments;
            if (runs is null || !runs.Any(r => r.IsMention))
            {
                Inlines?.Clear();
                Text = Body;
                return;
            }

            Text = null;
            Inlines ??= [];
            Inlines.Clear();
            foreach (ChatTextSegment run in runs)
            {
                var piece = new Run(run.Text);
                if (run.IsMention)
                {
                    piece.FontWeight = FontWeight.Bold;
                    if (this.TryFindResource("Bazaar.brush.color.text.accent", ActualThemeVariant, out object? brush) && brush is IBrush accent)
                        piece.Foreground = accent;
                    else
                        piece.Foreground = Brushes.DodgerBlue;
                }

                Inlines.Add(piece);
            }

        }
        finally
        {
            _building = false;
        }
    }
}
