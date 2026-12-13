using Bazaar.Contracts.Gc;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Gc.Write;

/// <summary>
/// The sealed text of a message's first version. Encryption belongs to the personal-data service (doc 01 WP6), so the
/// writer stores the ciphertext it is given and never sees plaintext.
/// </summary>
/// <param name="BodyCiphertext">The encrypted body.</param>
/// <param name="KeyId">The key the body is sealed under.</param>
/// <param name="Nonce">The cipher nonce, when the cipher uses one.</param>
public sealed record MessageBody(ReadOnlyMemory<byte> BodyCiphertext, Guid KeyId, ReadOnlyMemory<byte> Nonce = default);

/// <summary>
/// The sealed form of an event's payload: ciphertext plus the id of the key it is sealed under. The log stores the bytes
/// it is given and never holds a key (doc 01, doc 61). Both parts are always present together.
/// </summary>
/// <param name="Ciphertext">The sealed bytes. Not empty.</param>
/// <param name="KeyId">The key the bytes are sealed under.</param>
public sealed record SealedPayload(ReadOnlyMemory<byte> Ciphertext, Guid KeyId);

/// <summary>
/// One event to append. Seq, event id and time are assigned by the writer; provenance is set by the caller from the
/// authenticated session, never from client input.
/// </summary>
/// <param name="GcId">The group chat.</param>
/// <param name="Kind">A registered event kind (<see cref="GcEventKinds"/>).</param>
/// <param name="AuthorKind">Who writes it.</param>
/// <param name="AuthorId">Principal or system id of the writer.</param>
/// <param name="SourceTrust">Where the content came from.</param>
/// <param name="ClientMsgId">Idempotency key, unique per author within the GC. A repeat returns the original event.</param>
public sealed record AppendRequest(
    Guid GcId,
    string Kind,
    AuthorKind AuthorKind,
    Guid AuthorId,
    SourceTrust SourceTrust,
    string ClientMsgId)
{
    /// <summary>Longest accepted <see cref="ClientMsgId"/>.</summary>
    public const int MaxClientMsgIdLength = 200;

    /// <summary>Longest accepted <see cref="WithdrawnByImport"/>.</summary>
    public const int MaxWithdrawnByImportLength = 200;

    /// <summary>The writing session, when there is one.</summary>
    public Guid? SessionId { get; init; }

    /// <summary>
    /// Whether the event was tainted when written (doc 15). Null lets the trust hook derive it from the author kind and
    /// source trust; an explicit value is kept as given.
    /// </summary>
    public bool? TaintedAtWrite { get; init; }

    /// <summary>Taint lineage as a JSON array, or null. The trust hook never invents lineage; it only checks the shape.</summary>
    public string? TaintSourcesJson { get; init; }

    /// <summary>Earlier seq this event refers to.</summary>
    public long? TargetSeq { get; init; }

    /// <summary>Seq this event replies to.</summary>
    public long? ReplyToSeq { get; init; }

    /// <summary>The message a <c>message_edit</c> event changes. Required for that kind, unused otherwise.</summary>
    public Guid? MessageId { get; init; }

    /// <summary>The version a <c>message_edit</c> event creates (2 or more). Required for that kind, unused otherwise.</summary>
    public int? Version { get; init; }

    /// <summary>
    /// The import job id when this <c>message_edit</c> withdraws an import's message (doc 01 Edits, doc 44 8.8, PROPOSED), or
    /// null. Only the system principal writes it. The message body is a copy of the text it withdraws; earlier versions stay.
    /// </summary>
    public string? WithdrawnByImport { get; init; }

    /// <summary>
    /// The membership state this event writes (a join or a leave), or null. The writer sets its joined and left seqs to the
    /// event's own seq, so the caller's values are only a plan.
    /// </summary>
    public MembershipChange? Membership { get; init; }

    /// <summary>
    /// [PROPOSED] A change of the GC's archived state written together with this <c>system</c> event, or null. The writer sets or
    /// clears <c>archived_at</c> in the same transaction as the event, and an <see cref="GcArchiveChange.Unarchive"/> is the one
    /// write an archived GC accepts. Nothing is deleted.
    /// </summary>
    public GcArchiveChange? Archive { get; init; }

    /// <summary>
    /// The head the caller planned against. When set and the head under the lock differs, the writer throws
    /// <see cref="GcStaleHeadException"/> and writes nothing. A repeat of an earlier key is still answered with the original.
    /// </summary>
    public long? ExpectedHeadSeq { get; init; }

    /// <summary>Kind-specific payload as JSON text.</summary>
    public string? PayloadJson { get; init; }

    /// <summary>
    /// The event's sealed payload, or null (the default). When set, the writer stores the ciphertext in <c>payload_ct</c> and the
    /// key id in <c>key_id</c>; both are set or both null. A repeat of an earlier key returns the original event with its
    /// original sealed bytes.
    /// </summary>
    public SealedPayload? Sealed { get; init; }

    /// <summary>The message body; required for kind <c>message</c>, not allowed otherwise.</summary>
    public MessageBody? Message { get; init; }

    /// <summary>Principals mentioned. Already validated against membership by the caller (doc 01 WP8).</summary>
    public IReadOnlyList<Guid> Mentions { get; init; } = [];

    /// <summary>
    /// The Soul version the author produced this event under (doc 07 "Versioning"), set by the server from
    /// <see cref="ISoulBindings"/>, never from client input. Only an agent-authored event carries one. The writer checks it
    /// with <see cref="ISoulBindings.IsValidStampAsync"/> before it writes, because the log has no foreign key to Souls.
    /// A repeat of an earlier key returns the original event with its original stamp.
    /// </summary>
    public SoulRef? Soul { get; init; }

    /// <summary>
    /// The agent turn whose final text this message is (doc 01 "Turn link on a message", PROPOSED), set by the server from the
    /// agent post path, never from client input. Only an agent-authored <c>message</c> event carries one. It is stored on the
    /// message row once, at insert, so the cost chip can join usage on it; a repeat of an earlier key keeps the original row.
    /// </summary>
    public Guid? TurnId { get; init; }

    /// <summary>
    /// [PROPOSED, docs/design/01 "References in one transaction"] The message's attachments. The writer seals each snapshot and inserts the
    /// <c>entry_ref</c> rows in the transaction of the message event, at its seq, so the two are never visible apart. Only a first message
    /// version (kind <c>message</c>) may carry them; at most <see cref="AppendRef.MaxPerMessage"/>, no duplicate <c>(kind, id)</c>. A repeat of
    /// an earlier key returns the original event and writes no second set.
    /// </summary>
    public IReadOnlyList<AppendRef> Refs { get; init; } = [];
}

/// <summary>
/// [PROPOSED] One attachment written with a message (docs/design/01 "Attachments"): an <c>entry_ref</c> row whose seq is the message's.
/// </summary>
/// <param name="Kind">One of the <c>entry_ref</c> kinds: <c>pr</c>, <c>task</c>, <c>vault_doc</c>, <c>gc</c>, <c>blob</c>, <c>decision</c>.</param>
/// <param name="Id">The target's id within its kind, 1 to <see cref="MaxIdLength"/> characters.</param>
/// <param name="SnapshotJson">The target's state frozen at post, as a JSON object (<c>{}</c> when there is nothing to freeze).</param>
public sealed record AppendRef(string Kind, string Id, string SnapshotJson)
{
    /// <summary>The ceiling of <c>gc.refs_max_per_message</c>: the most references one message may carry.</summary>
    public const int MaxPerMessage = 20;

    /// <summary>Longest accepted <see cref="Id"/>.</summary>
    public const int MaxIdLength = 300;

    /// <summary>The kinds an <c>entry_ref</c> row accepts.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["pr", "task", "vault_doc", "gc", "blob", "decision", "approval"];
}

/// <summary>[PROPOSED] How an event changes the archived state of its GC.</summary>
public enum GcArchiveChange
{
    /// <summary>Sets <c>archived_at</c> to the event's time.</summary>
    Archive,

    /// <summary>Clears <c>archived_at</c>.</summary>
    Unarchive,
}

/// <summary>The stored identity of an appended event.</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="Seq">The event's gap-free seq.</param>
/// <param name="EventId">The event's id.</param>
/// <param name="Duplicate">True when the idempotency key had been used and this is the original event.</param>
/// <param name="CreatedAt">When the original event was written.</param>
/// <param name="MessageId">The message the event wrote or edited, or null for an event that carries no message. A repeat returns the original's.</param>
public sealed record AppendResult(Guid GcId, long Seq, Guid EventId, bool Duplicate, DateTimeOffset CreatedAt, Guid? MessageId = null);
