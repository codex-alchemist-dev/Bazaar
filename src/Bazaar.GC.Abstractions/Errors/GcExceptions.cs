namespace Bazaar.Server.Gc;

/// <summary>The group chat does not exist.</summary>
public sealed class GcNotFoundException(Guid gcId) : Exception($"Group chat {gcId} does not exist.")
{
    public Guid GcId { get; } = gcId;
}

/// <summary>
/// Two edits of the same message planned against the same version. The later write hit the message-version key, so it wrote nothing
/// and the caller should reload the message and try again.
/// </summary>
public sealed class GcMessageVersionConflictException(Guid gcId, Guid messageId) : Exception($"Message {messageId} in GC {gcId} was edited at the same time.")
{
    public Guid GcId { get; } = gcId;

    public Guid MessageId { get; } = messageId;
}

/// <summary>The group chat is archived, and archived GCs take no appends (docs/design/01, archive).</summary>
public sealed class GcArchivedException(Guid gcId) : Exception($"Group chat {gcId} is archived.")
{
    public Guid GcId { get; } = gcId;
}

/// <summary>The viewer may not read this group chat.</summary>
public sealed class GcAccessDeniedException(Guid gcId) : Exception($"Access to group chat {gcId} is denied.")
{
    public Guid GcId { get; } = gcId;
}
