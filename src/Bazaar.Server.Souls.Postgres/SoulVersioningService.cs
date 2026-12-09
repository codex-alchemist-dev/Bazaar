using System.Text;
using System.Text.RegularExpressions;
using Bazaar.Contracts.Soul;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Souls;
using Npgsql;

namespace Bazaar.Server.Souls.Postgres;

/// <summary>
/// Append-only version chain for a Soul over <c>soul_versions</c> (migration 0014, docs/design/07-soul-system.md).
/// An append takes a per-Soul advisory lock, reads the head, and refuses unless the caller's expected version is still
/// the head. The primary key is the backstop: a concurrent insert that gets past the lock still cannot fork the chain.
/// New rows hold the preferences sealed under the Soul's column scope (doc 63 section 9, class A); a row written before the
/// seal migration keeps its plain text and is read as is.
/// </summary>
public sealed partial class SoulVersioningService(NpgsqlDataSource dataSource, IColumnSealer sealer) : ISoulVersioning
{
    private const string _lockSql = "SELECT pg_advisory_xact_lock(hashtextextended(@lock_key, 0))";

    private const string _headSql = "SELECT COALESCE(max(version), 0)::int FROM soul_versions WHERE soul_id = @soul_id";

    private const string _insertSql = """
        INSERT INTO soul_versions (soul_id, version, parent_version, charter_sha256, preferences_ct, preferences_nonce, preferences_key_id, content_sha256, author, reason, decision_ref)
        VALUES (@soul_id, @version, @parent_version, @charter_sha256, @preferences_ct, @preferences_nonce, @preferences_key_id, @content_sha256, @author, @reason, @decision_ref)
        RETURNING created_at
        """;

    private const string _selectSql = """
        SELECT soul_id, version, parent_version, charter_sha256, preferences, content_sha256, author, reason, decision_ref, created_at,
               preferences_ct, preferences_nonce, preferences_key_id
        FROM soul_versions
        """;

    /// <inheritdoc />
    public async Task<SoulVersion> AppendAsync(SoulVersionAppend append, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(append);
        ValidateAppend(append);
        var preferences = SoulCanonicalJson.Canonicalize(append.PreferencesJson);
        var contentSha256 = SoulContentHash.Compute(append.CharterSha256, preferences);

        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var lockCmd = conn.CreateCommand())
        {
            lockCmd.Transaction = tx;
            lockCmd.CommandText = _lockSql;
            lockCmd.Parameters.AddWithValue("lock_key", $"soul_version:{append.SoulId:D}");
            await lockCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        var head = await ReadHeadAsync(conn, tx, append.SoulId, cancellationToken).ConfigureAwait(false);
        if (head != append.ExpectedVersion)
            throw new SoulVersionConflictException(append.SoulId, append.ExpectedVersion, head);

        var version = head + 1;
        var decisionRef = string.IsNullOrWhiteSpace(append.DecisionRef) ? null : append.DecisionRef.Trim();
        var author = append.Author.Trim();
        var reason = append.Reason.Trim();
        DateTimeOffset createdAt;
        try
        {
            await using var insert = conn.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = _insertSql;
            insert.Parameters.AddWithValue("soul_id", append.SoulId);
            insert.Parameters.AddWithValue("version", version);
            insert.Parameters.AddWithValue("parent_version", version == 1 ? DBNull.Value : head);
            insert.Parameters.AddWithValue("charter_sha256", append.CharterSha256);
            var sealedPreferences = await sealer.SealAsync(Encoding.UTF8.GetBytes(preferences), ContextFor(append.SoulId, version), cancellationToken).ConfigureAwait(false);
            insert.Parameters.AddWithValue("preferences_ct", sealedPreferences.Ciphertext.ToArray());
            insert.Parameters.AddWithValue("preferences_nonce", sealedPreferences.Nonce.ToArray());
            insert.Parameters.AddWithValue("preferences_key_id", sealedPreferences.KeyId);
            insert.Parameters.AddWithValue("content_sha256", contentSha256);
            insert.Parameters.AddWithValue("author", author);
            insert.Parameters.AddWithValue("reason", reason);
            insert.Parameters.AddWithValue("decision_ref", (object?)decisionRef ?? DBNull.Value);
            var stamp = (DateTime)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            createdAt = new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new SoulVersionConflictException(append.SoulId, append.ExpectedVersion, null);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SoulVersion(
            append.SoulId,
            version,
            version == 1 ? null : head,
            append.CharterSha256,
            preferences,
            contentSha256,
            author,
            reason,
            decisionRef,
            createdAt);
    }

    /// <inheritdoc />
    public async Task<int> GetHeadAsync(Guid soulId, CancellationToken cancellationToken = default)
    {
        await using var conn = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await ReadHeadAsync(conn, null, soulId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SoulVersion?> GetAsync(Guid soulId, int version, CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_selectSql + " WHERE soul_id = @soul_id AND version = @version");
        cmd.Parameters.AddWithValue("soul_id", soulId);
        cmd.Parameters.AddWithValue("version", version);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? await MapAsync(reader, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SoulVersion>> ListAsync(Guid soulId, CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_selectSql + " WHERE soul_id = @soul_id ORDER BY version");
        cmd.Parameters.AddWithValue("soul_id", soulId);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var versions = new List<SoulVersion>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            versions.Add(await MapAsync(reader, cancellationToken).ConfigureAwait(false));
        return versions;
    }

    private static async Task<int> ReadHeadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid soulId, CancellationToken cancellationToken)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = _headSql;
        cmd.Parameters.AddWithValue("soul_id", soulId);
        return (int)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>The column seal context of a version's preferences: bound to the table, column, row and the Soul's scope, so a value cannot be moved.</summary>
    /// <summary>
    /// How the privileged backfill seals preferences written before migration souls/0003 (doc 63 section 9). It uses the same
    /// context the runtime does, so a backfilled row opens exactly like a new one.
    /// </summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "soul_versions", ["soul_id", "version"], "preferences", "preferences_ct", "preferences_nonce", "preferences_key_id",
        [],
        (keys, _) => ContextFor(Guid.Parse(keys[0]), int.Parse(keys[1], System.Globalization.CultureInfo.InvariantCulture)));

    private static ColumnSealContext ContextFor(Guid soulId, int version) =>
        new("soul_versions", "preferences", $"{soulId:D}:{version}", $"soul:{soulId:D}");

    private async Task<SoulVersion> MapAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        var soulId = reader.GetGuid(0);
        var version = reader.GetInt32(1);
        string preferences;
        if (!reader.IsDBNull(4))
        {
            // A row from before the seal migration.
            preferences = reader.GetString(4);
        }
        else
        {
            var sealedValue = new SealedColumnValue(reader.GetFieldValue<byte[]>(10), reader.GetFieldValue<byte[]>(11), reader.GetGuid(12));
            preferences = Encoding.UTF8.GetString(await sealer.OpenAsync(sealedValue, ContextFor(soulId, version), cancellationToken).ConfigureAwait(false));
        }

        return new SoulVersion(
            soulId,
            version,
            reader.IsDBNull(2) ? null : reader.GetInt32(2),
            reader.GetString(3),
            preferences,
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetFieldValue<DateTimeOffset>(9));
    }

    private static void ValidateAppend(SoulVersionAppend append)
    {
        if (append.SoulId == Guid.Empty)
            throw new ArgumentException("A Soul id is required.", nameof(append));
        if (append.ExpectedVersion < 0)
            throw new ArgumentOutOfRangeException(nameof(append), append.ExpectedVersion, "The expected version cannot be negative.");
        if (!Sha256Pattern().IsMatch(append.CharterSha256))
            throw new ArgumentException("The charter hash must be lowercase hex SHA-256.", nameof(append));
        if (string.IsNullOrWhiteSpace(append.Author))
            throw new ArgumentException("An author is required.", nameof(append));
        if (string.IsNullOrWhiteSpace(append.Reason))
            throw new ArgumentException("A reason is required.", nameof(append));
    }

    [GeneratedRegex("^[0-9a-f]{64}\\z")]
    private static partial Regex Sha256Pattern();
}
