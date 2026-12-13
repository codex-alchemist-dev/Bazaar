using Avalonia.Controls;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Chat.Avalonia;

namespace Bazaar.Client.Chat.Attachments.Avalonia;

/// <summary>Decorates the head's <see cref="IChatViewFactory"/> so every chat view it builds draws attachments and can attach a card or a file.</summary>
public sealed class AttachmentsChatViewFactory(IChatViewFactory inner, ChatAttachmentPresenter presenter) : IChatViewFactory
{
    private readonly IChatViewFactory _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly ChatAttachmentPresenter _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));

    /// <summary>
    /// Builds the decorator over the head's server endpoint: blobs and Vault previews over HTTP with the endpoint's credential (read on each
    /// request), cards from <c>board.snapshot</c> of <paramref name="projectId"/> when the head has a project and a socket.
    /// </summary>
    public static AttachmentsChatViewFactory ForEndpoint(IChatViewFactory inner, ServerEndpoint endpoint, IWireRequester? requests, Guid? projectId)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var http = endpoint.CreateHttpClient();
        var services = new ChatAttachmentServices(
            requests is not null && projectId is { } project && project != Guid.Empty ? new WireChatCardSource(requests, project) : null,
            new HttpChatBlobTransfer(http, () => endpoint.Credential),
            new HttpVaultDocPreviewSource(http, () => endpoint.Credential));
        return new(inner, new ChatAttachmentPresenter(services));
    }

    /// <inheritdoc />
    public Control Create(IChatViewModel chat)
    {
        Control view = _inner.Create(chat);
        if (view is ChatView chatView) chatView.AttachmentPresenter = _presenter;
        return view;
    }
}
