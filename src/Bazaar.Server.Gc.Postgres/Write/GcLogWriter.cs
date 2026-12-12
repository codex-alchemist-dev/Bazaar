using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Gc.Provenance;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Gc.Write;
using Bazaar.Souls.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Appends to the GC log (docs/design/01, 04 "GC append"). One transaction per call:
/// <list type="number">
/// <item>Lock the <c>gc</c> row (<c>FOR UPDATE</c>) and look up the idempotency keys in the same round trip. The row lock is
/// what serialises writers per GC; because it is taken before anything is written, a repeated key is answered without
/// consuming a seq, and concurrent repeats see each other's committed row.</item>
/// <item>One batch: advance <c>head_seq</c> and insert the events, message rows, mentions and <c>entry_ref</c> attachment rows
/// (doc 01, "References in one transaction"; each snapshot is sealed once its seq is known, before the batch runs).</item>
/// <item>Commit, then hand the new head to the notifier. NOTIFY is never sent inside the transaction (spike S3).</item>
/// </list>
/// A rollback undoes the counter with the rows, so a failed append leaves no gap. If the commit's outcome is unknown (the
/// connection dropped), the caller retries with the same key and gets the original event or a fresh append.
/// </summary>
public sealed class GcLogWriter(NpgsqlDataSource dataSource, IGcNotifier notifier, TimeProvider? timeProvider = null, IGcTrustHook? trustHook = null, ISoulBindings? soulBindings = null, IColumnSealer? sealer = null) : IGcLogWriter
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly IGcTrustHook _trust = trustHook ?? new DefaultGcTrustHook();

    private const string _locksql = """
        SELECT head_seq, archived_at IS NOT NULL FROM gc WHERE gc_id = $1 FOR UPDATE
        """;

    private const string _keyssql = """
        SELECT k.ord, e.seq, e.event_id, e.created_at, e.message_id
        FROM unnest($2::uuid[], $3::text[]) WITH ORDINALITY AS k(author_id, client_msg_id, ord)
        JOIN gc_event e ON e.gc_id = $1 AND e.author_id = k.author_id AND e.client_msg_id = k.client_msg_id
        """;

    private const string _advancesql = "UPDATE gc SET head_seq = head_seq + $2 WHERE gc_id = $1";

    private const string _inserteventsql = """
        INSERT INTO gc_event (gc_id, seq, event_id, kind, author_kind, author_id, session_id, source_trust,
                              tainted_at_write, taint_sources, message_id, version, target_seq, reply_to_seq,
                              payload, client_msg_id, created_at, soul_id, soul_version, payload_ct, key_id)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::jsonb, $11, $12, $13, $14, $15::jsonb, $16, $17, $18, $19, $20, $21)
        """;

    private const string _insertmessagesql = "INSERT INTO gc_message (gc_id, message_id, first_seq, author_id, turn_id) VALUES ($1, $2, $3, $4, $5)";

    private const string _insertversionsql = """
        INSERT INTO gc_message_version (gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id, created_at, soul_id, soul_version)
        VALUES ($1, $2, 1, $3, $4, $5, $6, $7, $8, $9, $10)
        """;

    // An edit adds a version of a message that already exists: no gc_message row, and the version number comes from the request.
    private const string _insertEditVersionSql = """
        INSERT INTO gc_message_version (gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id, created_at, soul_id, soul_version, withdrawn_by_import)
        VALUES ($1, $2, $9, $3, $4, $5, $6, $7, $8, $10, $11, $12)
        """;

    // A join or a leave is a new state row keyed by its own seq (gc_member is append-only; the key includes joined_seq).
    private const string _insertmembersql = "INSERT INTO gc_member (gc_id, principal_id, role, joined_seq, left_seq) VALUES ($1, $2, $3, $4, $5)";

    // [PROPOSED] The archived state changes in the transaction of the system event that records it.
    private const string _archivesql = "UPDATE gc SET archived_at = $2 WHERE gc_id = $1";

    // The gc_archived_at_guard trigger (gc/0009) refuses any clearing of archived_at unless this transaction-local flag is on. The flag is
    // on for the one unarchive UPDATE only, and set back to off right after it, so nothing else in the transaction can clear the stamp.
    private const string _allowunarchivesql = "SELECT set_config('bazaar.allow_unarchive', 'on', true)";

    private const string _unarchivesql = "UPDATE gc SET archived_at = NULL WHERE gc_id = $1";

    private const string _disallowunarchivesql = "SELECT set_config('bazaar.allow_unarchive', 'off', true)";

    private const string _insertmentionssql = """
        INSERT INTO gc_mention (gc_id, seq, target_principal_id)
        SELECT $1, $2, t FROM unnest($3::uuid[]) AS t
        """;

    /// <inheritdoc />
    public async Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var results = await AppendManyAsync([request], ct).ConfigureAwait(false);
        return results[0];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
            return [];
        requests = ResolveTrust(requests);
        var gcId = Validate(requests);
        if (sealer is null && requests.Any(r => r.Refs.Count > 0))
            throw new InvalidOperationException("Attachments cannot be written: no IColumnSealer is registered with the GC log writer.");
        await ValidateSoulStampsAsync(requests, ct).ConfigureAwait(false);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var (head, existing) = await LockAndLookupAsync(conn, tx, gcId, requests, ct).ConfigureAwait(false);

        var results = new AppendResult[requests.Count];
        var fresh = new List<(int Index, long Seq)>();
        var next = head;
        for (var i = 0; i < requests.Count; i++)
        {
            if (existing.TryGetValue(i, out var found))
            {
                results[i] = new AppendResult(gcId, found.Seq, found.EventId, Duplicate: true, found.CreatedAt, found.MessageId);
            }
            else
            {
                next++;
                fresh.Add((i, next));
            }
        }

        // A plan made against an older head may no longer hold (a removal or a role change can land in between), so it is not written.
        foreach (var (index, _) in fresh)
        {
            if (requests[index].ExpectedHeadSeq is { } expected && expected != head)
                throw new GcStaleHeadException(gcId, expected, head);
        }

        if (fresh.Count > 0)
        {
            var now = TruncateToMicroseconds(_time.GetUtcNow());
            try
            {
                await WriteAsync(conn, tx, gcId, requests, fresh, now, results, ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && ex.ConstraintName == "gc_message_version_pkey")
            {
                // Two edits planned against the same version: the second loses the key, and the transaction rolls back.
                var messageId = requests.FirstOrDefault(r => r.MessageId is not null)?.MessageId ?? Guid.Empty;
                throw new GcMessageVersionConflictException(gcId, messageId);
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);

        if (fresh.Count > 0)
            notifier.Notify(gcId, next);
        return results;
    }

    // Runs before the transaction opens: the trust hook is pure and must not see or change the log state.
    private List<AppendRequest> ResolveTrust(IReadOnlyList<AppendRequest> requests)
    {
        var resolved = new List<AppendRequest>(requests.Count);
        foreach (var r in requests)
            resolved.Add(_trust.Resolve(r));
        return resolved;
    }

    // timestamptz keeps microseconds; returning the same value a later read (or a duplicate answer) will see.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset t) => new(t.UtcTicks - (t.UtcTicks % 10), TimeSpan.Zero);

    // Runs before the transaction opens. The log has no foreign key to Souls, so a stamp is only as good as this check: it must
    // belong to an agent author and name a real version of a Soul that agent is, or once was, bound to.
    private async Task ValidateSoulStampsAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct)
    {
        foreach (var r in requests)
        {
            if (r.Soul is not { } stamp)
                continue;
            if (r.AuthorKind != AuthorKind.Agent)
                throw new ArgumentException("Only an agent-authored event carries a Soul stamp.", nameof(requests));
            if (soulBindings is null)
                throw new InvalidOperationException("A Soul stamp cannot be validated: no ISoulBindings is registered with the GC log writer.");
            if (!await soulBindings.IsValidStampAsync(r.AuthorId, stamp, ct).ConfigureAwait(false))
                throw new ArgumentException($"Soul stamp {stamp.SoulId:D} v{stamp.Version} is not a real version bound to author {r.AuthorId:D}.", nameof(requests));
        }
    }

    private static Guid Validate(IReadOnlyList<AppendRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests[0]);
        var gcId = requests[0].GcId;
        var keys = new HashSet<(Guid, string)>();
        foreach (var r in requests)
        {
            ArgumentNullException.ThrowIfNull(r);
            if (r.GcId != gcId)
                throw new ArgumentException("All events in one append must target the same GC.", nameof(requests));
            if (string.IsNullOrWhiteSpace(r.Kind))
                throw new ArgumentException("Kind is required.", nameof(requests));
            if (string.IsNullOrEmpty(r.ClientMsgId) || r.ClientMsgId.Length > AppendRequest.MaxClientMsgIdLength)
                throw new ArgumentException($"ClientMsgId must be 1 to {AppendRequest.MaxClientMsgIdLength} characters.", nameof(requests));
            if (!keys.Add((r.AuthorId, r.ClientMsgId)))
                throw new ArgumentException($"Duplicate idempotency key '{r.ClientMsgId}' within one append.", nameof(requests));
            var isMessage = r.Kind == GcEventKinds.Message;
            var isEdit = r.Kind == GcEventKinds.MessageEdit;
            if ((isMessage || isEdit) != (r.Message is not null))
                throw new ArgumentException(
                    isMessage || isEdit ? "A message or edit event needs a Message body." : "Only a message or edit event carries a Message body.",
                    nameof(requests));
            if (isEdit && (r.MessageId is null || r.Version is null || r.Version < 2))
                throw new ArgumentException("An edit needs the message id and a version of 2 or more.", nameof(requests));
            if (r.WithdrawnByImport is { } job)
            {
                if (!isEdit)
                    throw new ArgumentException("Only a message edit can withdraw an import.", nameof(requests));
                if (r.AuthorKind != AuthorKind.System)
                    throw new ArgumentException("Only the system principal withdraws an import.", nameof(requests));
                if (job.Length is 0 or > AppendRequest.MaxWithdrawnByImportLength)
                    throw new ArgumentException($"WithdrawnByImport must be 1 to {AppendRequest.MaxWithdrawnByImportLength} characters.", nameof(requests));
            }
            if (r.TurnId is not null && (!isMessage || r.AuthorKind != AuthorKind.Agent))
                throw new ArgumentException("Only an agent-authored message carries a turn id.", nameof(requests));
            if (r.Mentions.Count > 0 && !isMessage)
                throw new ArgumentException("Only a message event carries mentions.", nameof(requests));
            if (r.Sealed is { } sealedPayload && (sealedPayload.Ciphertext.IsEmpty || sealedPayload.KeyId == Guid.Empty))
                throw new ArgumentException("A sealed payload needs non-empty ciphertext and a key id.", nameof(requests));
            if (r.Membership is not null && r.Message is not null)
                throw new ArgumentException("A membership event carries no message body.", nameof(requests));
            ValidateRefs(r);
            if (r.Archive is not null && (r.Kind != GcEventKinds.System || r.Message is not null || r.Membership is not null))
                throw new ArgumentException("An archive change rides only on a system event with no message body or membership change.", nameof(requests));
        }

        return gcId;
    }

    private static void ValidateRefs(AppendRequest r)
    {
        if (r.Refs.Count == 0)
            return;
        if (r.Kind != GcEventKinds.Message)
            throw new ArgumentException("Only a first message version (kind message) carries attachments.", nameof(r));
        if (r.Refs.Count > AppendRef.MaxPerMessage)
            throw new ArgumentException($"A message carries at most {AppendRef.MaxPerMessage} attachments.", nameof(r));
        var seen = new HashSet<(string, string)>();
        foreach (var a in r.Refs)
        {
            ArgumentNullException.ThrowIfNull(a);
            if (!EntryRefKinds.IsKnown(a.Kind))
                throw new ArgumentException($"Unknown attachment kind '{a.Kind}'.", nameof(r));
            if (string.IsNullOrEmpty(a.Id) || a.Id.Length > AppendRef.MaxIdLength)
                throw new ArgumentException($"An attachment id must be 1 to {AppendRef.MaxIdLength} characters.", nameof(r));
            if (string.IsNullOrWhiteSpace(a.SnapshotJson))
                throw new ArgumentException("An attachment needs a snapshot (use {} when there is nothing to freeze).", nameof(r));
            if (!seen.Add((a.Kind, a.Id)))
                throw new ArgumentException($"Duplicate attachment ({a.Kind}, {a.Id}).", nameof(r));
        }
    }

    private static async Task<(long Head, Dictionary<int, (long Seq, Guid EventId, DateTimeOffset CreatedAt, Guid? MessageId)> Existing)> LockAndLookupAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid gcId, IReadOnlyList<AppendRequest> requests, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(conn, tx);
        var lockCmd = new NpgsqlBatchCommand(_locksql);
        lockCmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        batch.BatchCommands.Add(lockCmd);

        var keysCmd = new NpgsqlBatchCommand(_keyssql);
        keysCmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        keysCmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = [.. requests.Select(r => r.AuthorId)] });
        keysCmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. requests.Select(r => r.ClientMsgId)] });
        batch.BatchCommands.Add(keysCmd);

        await using var reader = await batch.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            throw new GcNotFoundException(gcId);
        var head = reader.GetInt64(0);
        var archived = reader.GetBoolean(1);

        await reader.NextResultAsync(ct).ConfigureAwait(false);
        var existing = new Dictionary<int, (long, Guid, DateTimeOffset, Guid?)>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            existing[(int)reader.GetInt64(0) - 1] = (reader.GetInt64(1), reader.GetGuid(2), reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetGuid(4));

        // Archive blocks new events; answering a repeat of an event written before the archive stays allowed.
        // The one exception is a request that unarchives: it is how an archived GC comes back.
        if (archived && Enumerable.Range(0, requests.Count).Any(i => !existing.ContainsKey(i) && requests[i].Archive != GcArchiveChange.Unarchive))
            throw new GcArchivedException(gcId);
        return (head, existing);
    }

    private async Task WriteAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid gcId, IReadOnlyList<AppendRequest> requests,
        List<(int Index, long Seq)> fresh, DateTimeOffset now, AppendResult[] results, CancellationToken ct)
    {
        await using var batch = new NpgsqlBatch(conn, tx);
        batch.BatchCommands.Add(Cmd(_advancesql, P(gcId), P((long)fresh.Count)));

        foreach (var (index, seq) in fresh)
        {
            var r = requests[index];
            var eventId = Guid.CreateVersion7();
            var isEdit = r.Kind == GcEventKinds.MessageEdit;
            var messageId = r.Message is null ? (Guid?)null : isEdit ? r.MessageId : Guid.CreateVersion7();
            var version = r.Message is null ? (int?)null : isEdit ? r.Version : 1;
            batch.BatchCommands.Add(Cmd(
                _inserteventsql,
                P(gcId), P(seq), P(eventId), P(r.Kind), P(GcEnumText.ToText(r.AuthorKind)), P(r.AuthorId), N(r.SessionId),
                P(GcEnumText.ToText(r.SourceTrust)), P(r.TaintedAtWrite ?? false), N(r.TaintSourcesJson), N(messageId),
                N(version), N(r.TargetSeq), N(r.ReplyToSeq), N(r.PayloadJson), P(r.ClientMsgId), P(now),
                N(r.Soul?.SoulId), N(r.Soul?.Version),
                r.Sealed is { } sealedPayload ? PBytes(sealedPayload.Ciphertext) : NullBytes(), N(r.Sealed?.KeyId)));

            if (r.Message is { } body && messageId is { } mid)
            {
                if (isEdit)
                {
                    batch.BatchCommands.Add(Cmd(_insertEditVersionSql, P(gcId), P(mid), P(seq), PBytes(body.BodyCiphertext), body.Nonce.IsEmpty ? NullBytes() : PBytes(body.Nonce), P(body.KeyId), P(r.AuthorId), P(now), P(version!.Value), N(r.Soul?.SoulId), N(r.Soul?.Version), N(r.WithdrawnByImport)));
                }
                else
                {
                    batch.BatchCommands.Add(Cmd(_insertmessagesql, P(gcId), P(mid), P(seq), P(r.AuthorId), N(r.TurnId)));
                    batch.BatchCommands.Add(Cmd(_insertversionsql, P(gcId), P(mid), P(seq), PBytes(body.BodyCiphertext), body.Nonce.IsEmpty ? NullBytes() : PBytes(body.Nonce), P(body.KeyId), P(r.AuthorId), P(now), N(r.Soul?.SoulId), N(r.Soul?.Version)));
                    if (r.Mentions.Count > 0)
                        batch.BatchCommands.Add(Cmd(_insertmentionssql, P(gcId), P(seq), P<Guid[]>([.. r.Mentions.Distinct()])));
                }
            }

            foreach (var attachment in r.Refs)
                batch.BatchCommands.Add(await RefCmdAsync(gcId, seq, attachment, ct).ConfigureAwait(false));

            if (r.Membership is { } member)
            {
                // The state row takes the event's own seq. A leave keeps the same role and sets left_seq to that seq.
                var left = member.Leaves ? seq : (long?)null;
                batch.BatchCommands.Add(Cmd(_insertmembersql, P(gcId), P(member.PrincipalId), P(member.Role), P(seq), N(left)));
            }

            if (r.Archive is { } archiveChange)
            {
                if (archiveChange == GcArchiveChange.Archive)
                {
                    batch.BatchCommands.Add(Cmd(_archivesql, P(gcId), P(now)));
                }
                else
                {
                    batch.BatchCommands.Add(Cmd(_allowunarchivesql));
                    batch.BatchCommands.Add(Cmd(_unarchivesql, P(gcId)));
                    batch.BatchCommands.Add(Cmd(_disallowunarchivesql));
                }
            }

            results[index] = new AppendResult(gcId, seq, eventId, Duplicate: false, now, messageId);
        }

        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // Same sealing and columns as EntryRefStore.InsertAsync; ON CONFLICT DO NOTHING keeps a repeated key's first snapshot.
    private async Task<NpgsqlBatchCommand> RefCmdAsync(Guid gcId, long seq, AppendRef attachment, CancellationToken ct)
    {
        var sealedSnapshot = await SealedJson.SealAsync(
            sealer!, attachment.SnapshotJson, EntryRefStore.ContextFor(gcId, seq, attachment.Kind, attachment.Id), ct).ConfigureAwait(false);
        return Cmd(
            EntryRefStore.InsertSql,
            P(gcId), P(seq), P(attachment.Kind), P(attachment.Id), P(EntryRefStore.MediaTypeOf(attachment.SnapshotJson)),
            P(sealedSnapshot.Ciphertext.ToArray()), P(sealedSnapshot.Nonce.ToArray()), P(sealedSnapshot.KeyId));
    }

    private static NpgsqlBatchCommand Cmd(string sql, params NpgsqlParameter[] parameters)
    {
        var cmd = new NpgsqlBatchCommand(sql);
        foreach (var p in parameters)
            cmd.Parameters.Add(p);
        return cmd;
    }

    private static NpgsqlParameter<T> P<T>(T value) => new NpgsqlParameter<T> { TypedValue = value };

    private static NpgsqlParameter NullBytes() => new() { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea };

    private static NpgsqlParameter<byte[]> PBytes(ReadOnlyMemory<byte> value) =>
        new NpgsqlParameter<byte[]> { TypedValue = value.ToArray(), NpgsqlDbType = NpgsqlDbType.Bytea };

    private static NpgsqlParameter N<T>(T? value) where T : struct =>
        value is { } v ? new NpgsqlParameter<T> { TypedValue = v } : new NpgsqlParameter { Value = DBNull.Value };

    private static NpgsqlParameter N(string? value) =>
        value is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text } : new NpgsqlParameter<string> { TypedValue = value };
}
