using Bazaar.Contracts.Gc;
namespace Bazaar.Contracts.Wire;

/// <summary>
/// Event <c>gc.message</c>: a message as a stream shows it. <see cref="N"/> is the message's log entry;
/// <see cref="Ev"/> is the version counter, so an edit repeats the original <c>n</c> with a higher <c>ev</c>
/// (doc 02, sequence numbers).
/// </summary>
/// <param name="GcId">The group chat.</param>
/// <param name="N">The message's log sequence number.</param>
/// <param name="Ev">Per-GC counter of this message version.</param>
/// <param name="MessageId">Stable message id across edits.</param>
/// <param name="AuthorId">Principal who wrote the message.</param>
/// <param name="Text">Text of this version.</param>
/// <param name="Ts">When the server wrote this version.</param>
/// <param name="Edited">True when this is not the first version.</param>
/// <param name="Mentions">Principals mentioned.</param>
/// <param name="ReplyToN">Sequence number of the entry this replies to.</param>
/// <param name="Withdrawn">True when the current version was withdrawn by an import; <paramref name="Text"/> is then a placeholder.</param>
/// <param name="AuthorRole">Role badge text [PROPOSED, doc 02]: <c>owner</c>, <c>human</c>, or an agent's free-text role. Null when unknown. Wire 1.1.</param>
/// <param name="AuthorModel">Model badge label such as <c>Haiku 5.5</c>, agents only [PROPOSED, doc 02]. Null when unknown. Wire 1.1.</param>
/// <param name="CostAmount">What the turn that wrote the message cost [PROPOSED, doc 02, doc 23]. Null with <paramref name="CostUnit"/> when unknown, never zero for unknown. Wire 1.1.</param>
/// <param name="CostUnit">Unit of <paramref name="CostAmount"/>, such as <c>usd</c>. Null when the amount is null. Wire 1.1.</param>
/// <param name="AuthorName">Display name of the author [PROPOSED, doc 02]: the agent row's name or the human's display name. Null when unknown. Wire 1.1.</param>
/// <param name="Refs">
/// [PROPOSED, wire 1.6] The message's attachments (docs/design/01 "Attachments", doc 02 "Message references on the wire"), ordered by
/// <c>(kind, id)</c>. Null when the message has none.
/// </param>
[WirePayload(WireTypes.GcMessage)]
public sealed record WireGcMessage(
    Guid GcId,
    long N,
    long Ev,
    Guid MessageId,
    Guid AuthorId,
    string Text,
    DateTimeOffset Ts,
    bool Edited,
    IReadOnlyList<Guid> Mentions,
    long? ReplyToN,
    bool Withdrawn = false,
    string? AuthorRole = null,
    string? AuthorModel = null,
    decimal? CostAmount = null,
    string? CostUnit = null,
    string? AuthorName = null,
    IReadOnlyList<WireEntryRef>? Refs = null);

/// <summary>
/// [PROPOSED, wire 1.6] One attachment of a message as the stream shows it: an <c>entry_ref</c> row (docs/design/01 "Attachments").
/// </summary>
/// <param name="Kind">One of <c>pr</c>, <c>task</c>, <c>vault_doc</c>, <c>gc</c>, <c>blob</c>, <c>decision</c>.</param>
/// <param name="Id">The target's id within its kind (a card id, a PR URL, a Vault path, a blob hash).</param>
/// <param name="Snapshot">The target's state frozen at post, as JSON object text (<c>{}</c> when nothing was frozen). Read only the fields you know.</param>
[WirePayload]
public sealed record WireEntryRef(string Kind, string Id, string Snapshot);

/// <summary>[PROPOSED, wire 1.6] One attachment a <c>gc.send</c> asks for. The server makes the snapshot; the client sends only the id.</summary>
/// <param name="Kind">One of the <c>entry_ref</c> kinds.</param>
/// <param name="Id">The target's id: a card id, an https PR URL, a Vault path, or the hash <c>POST /blobs</c> returned.</param>
/// <param name="MediaType">A hint for a blob's media type. The server never trusts it.</param>
[WirePayload]
public sealed record WirePostRef(string Kind, string Id, string? MediaType = null, string? Name = null);

/// <summary>Request <c>gc.send</c>. The envelope <c>id</c> is the idempotency key.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="Text">Message text.</param>
/// <param name="Mentions">Principals mentioned.</param>
/// <param name="ReplyToN">Sequence number replied to.</param>
/// <param name="MentionSpans">
/// [PROPOSED, wire 1.4] Structured mention spans over <paramref name="Text"/> (docs/design/01 "Mentions"). When present, the
/// server derives the message's mentions from the valid spans and ignores <paramref name="Mentions"/>; an invalid span is
/// dropped and its text stays plain. When null the id-only behaviour of <paramref name="Mentions"/> is unchanged.
/// </param>
/// <param name="Refs">
/// [PROPOSED, wire 1.6] Attachments written with the message in one transaction (docs/design/01 "Attachments"). A bad list (unknown
/// kind, duplicate, over <c>gc.refs_max_per_message</c>, a target the sender cannot see) refuses the whole send.
/// </param>
[WirePayload(WireTypes.GcSend)]
public sealed record GcSend(Guid GcId, string Text, IReadOnlyList<Guid>? Mentions, long? ReplyToN, IReadOnlyList<WireMentionSpan>? MentionSpans = null, IReadOnlyList<WirePostRef>? Refs = null);

/// <summary>
/// [PROPOSED, wire 1.4] One structured mention in a <c>gc.send</c> body: the text slice <c>[Start, Start + Length)</c> is the
/// mention (it begins with <c>@</c>) and names <c>PrincipalId</c>. Offsets count UTF-16 code units of <c>Text</c> exactly as sent
/// (the unit of .NET and JavaScript string indexes), so an emoji outside the BMP counts as two.
/// </summary>
/// <param name="Start">Zero-based UTF-16 offset of the first unit of the mention text.</param>
/// <param name="Length">Number of UTF-16 units the mention covers.</param>
/// <param name="PrincipalId">The stable principal id the client resolved the handle to.</param>
[WirePayload]
public sealed record WireMentionSpan(int Start, int Length, Guid PrincipalId);

/// <summary>Request <c>gc.edit</c>: replaces the text of a message the sender wrote. The envelope <c>id</c> is the idempotency key.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="MessageId">The message to edit.</param>
/// <param name="Text">The replacement text.</param>
[WirePayload(WireTypes.GcEdit)]
public sealed record GcEdit(Guid GcId, Guid MessageId, string Text);

/// <summary>Request <c>gc.member.add</c>: invites a principal. The envelope <c>id</c> is the idempotency key.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="PrincipalId">The principal to add.</param>
/// <param name="Kind">Human or agent. Owners are not added this way.</param>
/// <param name="Role">member or observer.</param>
[WirePayload(WireTypes.GcMemberAdd)]
public sealed record GcMemberAdd(Guid GcId, Guid PrincipalId, PrincipalKind Kind, string Role);

/// <summary>Request <c>gc.member.remove</c>: removes a principal. The owner may remove anyone; a member may remove only themselves.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="PrincipalId">The principal to remove.</param>
[WirePayload(WireTypes.GcMemberRemove)]
public sealed record GcMemberRemove(Guid GcId, Guid PrincipalId);

/// <summary>
/// [PROPOSED] Request <c>gc.archive</c>: archives a GC (docs/design/01, "Attachments, embeds, archiving"). Owner only. The envelope
/// <c>id</c> is the idempotency key. Nothing is deleted; children are not archived.
/// </summary>
/// <param name="GcId">The group chat.</param>
[WirePayload(WireTypes.GcArchive)]
public sealed record GcArchive(Guid GcId);

/// <summary>
/// [PROPOSED] Request <c>gc.unarchive</c>: unarchives a GC. The owner always may; any active member may when the operator setting
/// <c>gc.unarchive_policy</c> is <c>any-member</c>. The envelope <c>id</c> is the idempotency key.
/// </summary>
/// <param name="GcId">The group chat.</param>
[WirePayload(WireTypes.GcUnarchive)]
public sealed record GcUnarchive(Guid GcId);

/// <summary>[PROPOSED] Response to <c>gc.archive</c> and <c>gc.unarchive</c>.</summary>
/// <param name="N">The seq of the system event that archived or unarchived the GC.</param>
[WirePayload]
public sealed record GcArchiveResult(long N);

/// <summary>Response to <c>gc.send</c>.</summary>
/// <param name="N">The assigned log sequence number.</param>
/// <param name="Ev">The assigned version counter.</param>
[WirePayload]
public sealed record GcSendResult(long N, long Ev);

/// <summary>Request <c>gc.history</c>: older entries.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="Before">Return entries with <c>n</c> below this.</param>
/// <param name="Limit">Maximum entries.</param>
[WirePayload(WireTypes.GcHistory)]
public sealed record GcHistory(Guid GcId, long Before, int Limit);

/// <summary>Response to <c>gc.history</c>.</summary>
/// <param name="Items">Entries, oldest first.</param>
/// <param name="HasMore">True when older entries remain.</param>
[WirePayload]
public sealed record GcPage(IReadOnlyList<WireGcMessage> Items, bool HasMore);

/// <summary>Request <c>gc.read</c>: mark read.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="UpToN">Read up to and including this <c>n</c>.</param>
[WirePayload(WireTypes.GcRead)]
public sealed record GcRead(Guid GcId, long UpToN);
