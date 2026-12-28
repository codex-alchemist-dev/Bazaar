using Avalonia.Controls;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>Raised by <see cref="ChatView.VersionsRequested"/> when the person asks for an edited message's earlier versions.</summary>
/// <param name="line">The edited message.</param>
/// <param name="anchor">The control the request came from (the "edited" caption or the message), so a listener can place the versions next to it.</param>
public sealed class MessageVersionsRequestedEventArgs(ChatLine line, Control anchor) : EventArgs
{
    /// <summary>The edited message; <see cref="ChatLine.N"/> names it in its chat.</summary>
    public ChatLine Line { get; } = line;

    /// <summary>The control the request came from.</summary>
    public Control Anchor { get; } = anchor;
}
