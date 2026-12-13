using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>
/// The place in a message row where the attachment strip goes. It asks the enclosing <see cref="ChatView"/>'s presenter for a strip when it
/// is shown or its line changes; with no presenter, or a line with no attachments, it stays empty.
/// </summary>
public sealed class ChatAttachmentSlot : ContentControl
{
    /// <summary>The line whose attachments the slot shows.</summary>
    public static readonly StyledProperty<ChatLine?> LineProperty = AvaloniaProperty.Register<ChatAttachmentSlot, ChatLine?>(nameof(Line));

    private ChatLine? _drawn;

    public ChatLine? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LineProperty) Redraw();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _drawn = null;
        Redraw();
    }

    internal void Redraw(bool force = false)
    {
        ChatLine? line = Line;
        // A rebuilt line with the same attachments keeps its strip (and any open preview).
        if (!force && _drawn is not null && line is not null && Equals(_drawn.Attachments, line.Attachments) && Content is not null) return;
        _drawn = line;
        if (line is null || !line.HasAttachments)
        {
            Content = null;
            IsVisible = false;
            return;
        }

        var presenter = this.FindAncestorOfType<ChatView>()?.AttachmentPresenter;
        Content = presenter?.CreateStrip(line);
        IsVisible = Content is not null;
    }
}
