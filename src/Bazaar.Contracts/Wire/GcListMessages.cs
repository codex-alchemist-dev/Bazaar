namespace Bazaar.Contracts.Wire;

/// <summary>
/// Request <c>gc.list</c> [PROPOSED, doc 02, GC list]: the GCs the caller is an active member of. Only the caller's own
/// memberships are ever listed; archived GCs are not.
/// </summary>
/// <param name="Limit">Most items to return, 1 to 200.</param>
/// <param name="IncludeThinking">True to list the caller's Thinking GCs too (kind <c>thinking</c>); false leaves them out.</param>
[WirePayload(WireTypes.GcList)]
public sealed record GcListRequest(int Limit, bool IncludeThinking = false);

/// <summary>One GC in a <c>gc.list</c> answer.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="Title">The GC's stored title.</param>
/// <param name="Kind">The GC's type key as stored, such as <c>general</c>, <c>dm</c> or <c>thinking</c>.</param>
/// <param name="MemberCount">Active members.</param>
/// <param name="HeadSeq">The GC's last assigned sequence number.</param>
/// <param name="LastActivityTs">When the GC's last log entry was written; null for a GC with no entries.</param>
[WirePayload]
public sealed record GcListItem(Guid GcId, string Title, string Kind, int MemberCount, long HeadSeq, DateTimeOffset? LastActivityTs);

/// <summary>Response to <c>gc.list</c>.</summary>
/// <param name="Items">The caller's GCs, most recently active first.</param>
/// <param name="HasMore">True when the caller is in more GCs than <c>Limit</c> allowed.</param>
/// <param name="DefaultGcId">The GC a client should open by default under setting <c>gc.default_gc_rule</c>, or null when none qualifies.</param>
[WirePayload]
public sealed record GcListReply(IReadOnlyList<GcListItem> Items, bool HasMore, Guid? DefaultGcId);

/// <summary>
/// Request <c>gc.members</c> [PROPOSED, wire 1.5, doc 02 "GC members" and doc 01 "Mentions"]: who is an active member of one GC, so a
/// head can turn a typed <c>@name</c> into a mention span. Answered only to a caller with full read access to the GC; anyone else
/// gets the same <c>not_found</c> as for a GC that does not exist.
/// </summary>
/// <param name="GcId">The group chat.</param>
[WirePayload(WireTypes.GcMembers)]
public sealed record GcMembersRequest(Guid GcId);

/// <summary>One active member in a <c>gc.members</c> answer.</summary>
/// <param name="PrincipalId">The stable principal id; the value a mention span carries.</param>
/// <param name="Name">Display name; null when the server does not know one (the head then falls back to the id).</param>
/// <param name="Kind"><c>agent</c> or <c>human</c> (the owner is a human here).</param>
/// <param name="Role"><c>member</c> or <c>observer</c>.</param>
[WirePayload]
public sealed record GcMemberItem(Guid PrincipalId, string? Name, string Kind, string Role);

/// <summary>Response to <c>gc.members</c>.</summary>
/// <param name="Items">The active members, ordered by name then id.</param>
[WirePayload]
public sealed record GcMembersReply(IReadOnlyList<GcMemberItem> Items);
