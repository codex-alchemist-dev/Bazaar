using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.Chat.Attachments.Avalonia;

/// <summary>
/// The optional chat attachments module (docs/design/27, GC message pipeline items 6 and 7). It registers no pane and no command: the head
/// decorates its chat view factory with <see cref="AttachmentsChatViewFactory"/>; this module exists so the head's module host checks it like
/// every other first-party module (doc 41 section 8).
/// </summary>
public sealed class ChatAttachmentsModule : IClientModule
{
    /// <summary>The module id, also its manifest id.</summary>
    public const string ModuleId = "bazaar.chat-attachments";

    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(typeof(ChatAttachmentsModule), ModuleId, [], ["network:host"]);

    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
    }
}
