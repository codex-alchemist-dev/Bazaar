namespace Bazaar.Client.Chat.Abstractions;

/// <summary>One stored version of a message (doc 01: edits keep every version).</summary>
/// <param name="VersionNo">Version number, starting at 1.</param>
/// <param name="Text">Full text of this version.</param>
/// <param name="EditedAt">When this version was written.</param>
/// <param name="EditorId">Principal who wrote this version.</param>
public sealed record MessageVersion(int VersionNo, string Text, DateTimeOffset EditedAt, Guid EditorId);

/// <summary>The edit history of one message, oldest version first.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="MessageId">The message.</param>
/// <param name="Versions">Every version the viewer may see, oldest to newest.</param>
public sealed record MessageHistory(Guid GcId, Guid MessageId, IReadOnlyList<MessageVersion> Versions)
{
    /// <summary>True when there is more than one version, so the line shows its "edited" marker.</summary>
    public bool Edited => Versions.Count > 1;
}

/// <summary>
/// Source of a message's edit history for the "edited" view. A source only: it loads data and has no view. A failure to reach
/// the server throws, and the caller treats it as no history.
/// </summary>
public interface IMessageHistorySource
{
    /// <summary>The history of one message, or null when the server answers that the viewer cannot read it or it does not exist.</summary>
    Task<MessageHistory?> GetHistoryAsync(Guid gcId, Guid messageId, CancellationToken cancellationToken);
}
