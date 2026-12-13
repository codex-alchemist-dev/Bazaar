using Avalonia.Controls;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat.Avalonia;

/// <summary>
/// Draws attachments for a chat view (docs/design/27, GC message pipeline items 6 and 7). The chat module only leaves the slots; the optional
/// attachments module implements this and the head sets it on <see cref="ChatView.AttachmentPresenter"/>. Without one a line shows no strip and
/// the draft has no attach button.
/// </summary>
public interface IChatAttachmentPresenter
{
    /// <summary>The strip of chips under a message's text, or null to show nothing.</summary>
    Control? CreateStrip(ChatLine line);

    /// <summary>The attach button beside the draft box, or null for none. <paramref name="draft"/> receives the picks.</summary>
    Control? CreateAttachButton(IChatAttachmentDraft draft);

    /// <summary>The waiting attachments above the draft box, or null for none.</summary>
    Control? CreatePendingTray(IChatAttachmentDraft draft);
}
