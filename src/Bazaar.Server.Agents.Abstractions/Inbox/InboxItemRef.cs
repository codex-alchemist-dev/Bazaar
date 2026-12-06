namespace Bazaar.Server.Agents.Inbox;

/// <summary>
/// What a context source may know about one inbox item that woke a turn: its kind and where it came from. Ids only, never message
/// text. A source that serves one kind (a hand-over, a digest) reads these instead of querying the inbox.
/// </summary>
public sealed record InboxItemRef(string Kind, string? SourceRef, Guid? GcId, long? GcSeq);
