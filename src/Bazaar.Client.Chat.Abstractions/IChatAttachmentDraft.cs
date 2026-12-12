using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Bazaar.Client.Chat.Abstractions;

/// <summary>
/// The attachments waiting to go with the next message (docs/design/27, GC message pipeline item 7). A chat view model that supports
/// attaching implements it beside <see cref="IChatViewModel"/>; the optional attachments module fills it and never references the chat
/// implementation.
/// </summary>
public interface IChatAttachmentDraft : INotifyPropertyChanged
{
    /// <summary>The most attachments one message carries (the ceiling of <c>gc.refs_max_per_message</c>).</summary>
    const int MaxAttachments = 20;

    /// <summary>The attachments that go with the next send, in the order they were added.</summary>
    ObservableCollection<ChatAttachment> PendingAttachments { get; }

    /// <summary>True when at least one attachment is waiting.</summary>
    bool HasPendingAttachments { get; }

    /// <summary>True while an upload added with <see cref="TrackUpload"/> is still running; a send waits for it.</summary>
    bool IsUploading { get; }

    /// <summary>Adds an attachment. False when the same <c>(kind, id)</c> is already waiting or the list is full.</summary>
    bool Attach(ChatAttachment attachment);

    /// <summary>Removes a waiting attachment. False when it was not waiting.</summary>
    bool Detach(ChatAttachment attachment);

    /// <summary>
    /// Tracks an upload that ends in an attachment (or null when it failed or was cancelled). The attachment is added when it finishes, and a
    /// send started meanwhile waits for it.
    /// </summary>
    void TrackUpload(Task<ChatAttachment?> upload);
}
