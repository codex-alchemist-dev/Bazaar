using Avalonia.Controls;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>
/// Raised by <see cref="ChatView.AuthorSelected"/> when the person clicks an author's avatar in a row. PROPOSED trigger
/// (docs/design/41 section 4.9; the row layout is OPEN in docs/design/Bazaar.Windows.md).
/// </summary>
/// <param name="Line">The row whose avatar was clicked.</param>
/// <param name="Anchor">The avatar control, so a listener can place a card next to it.</param>
public sealed class AuthorSelectedEventArgs(ChatLine line, Control anchor) : EventArgs
{
    /// <summary>The row whose avatar was clicked; <see cref="ChatLine.AuthorId"/> names the author.</summary>
    public ChatLine Line { get; } = line;

    /// <summary>The avatar control that was clicked.</summary>
    public Control Anchor { get; } = anchor;
}
