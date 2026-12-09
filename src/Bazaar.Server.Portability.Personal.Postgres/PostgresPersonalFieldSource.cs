using System.Globalization;
using Npgsql;

namespace Bazaar.Server.Portability.Personal.Postgres;

/// <summary>
/// <see cref="IPersonalFieldSource"/> over the per-person encrypted data that exists today: the GC message bodies
/// (<c>gc_message_version</c>), each sealed under its author's <c>person_key</c> (docs/design/04, doc 44 section 4.6). The subject id is
/// the person id as 32 hex digits. A subject is a person with at least one <c>person_key</c> row; it is erased when every key row is
/// destroyed. Read-only: no statement here writes, and no key material is read (only the key id and the stored ciphertext).
/// </summary>
/// <remarks>
/// Envelopes are the bodies of the subject's live (not tombstoned) message versions. The field name is
/// <c>gc.message_body.&lt;gc&gt;.&lt;message&gt;.&lt;version&gt;</c>: ids of structure, never text. Other personal fields (calendar titles,
/// mirror rows, interrupt reasons, council reasoning) are owned by other modules and arrive through <see cref="IPersonalFieldContributor"/>
/// (merged by <see cref="CompositePersonalFieldSource"/>), not here.
/// </remarks>
public sealed class PostgresPersonalFieldSource(NpgsqlDataSource dataSource) : IPersonalFieldSource
{
    /// <summary>The field-name prefix of a GC message body.</summary>
    public const string BodyFieldPrefix = "gc.message_body.";

    private const string _subjectsSql = """
        SELECT person_id, bool_or(destroyed_at IS NULL) AS has_live_key, max(destroyed_at) AS last_destroyed
        FROM person_key
        GROUP BY person_id
        ORDER BY person_id
        """;

    private const string _envelopesSql = """
        SELECT v.gc_id, v.message_id, v.version, v.key_id, v.body_nonce, v.body_ct
        FROM person_key k
        JOIN gc_message_version v ON v.key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
          AND v.body_ct IS NOT NULL
        ORDER BY v.gc_id, v.message_id, v.version
        """;

    /// <summary>The subject id of a person: 32 lowercase hex digits (a valid exporter file name).</summary>
    public static string SubjectId(Guid personId) => personId.ToString("N", CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public async Task<IReadOnlyList<PersonalSubjectState>> ListSubjectsAsync(CancellationToken ct)
    {
        var result = new List<PersonalSubjectState>();
        await using var cmd = dataSource.CreateCommand(_subjectsSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var live = reader.GetBoolean(1);
            DateTimeOffset? erasedAt = !live && !await reader.IsDBNullAsync(2, ct).ConfigureAwait(false)
                ? reader.GetFieldValue<DateTimeOffset>(2)
                : null;
            result.Add(new PersonalSubjectState(SubjectId(reader.GetGuid(0)), Erased: !live, erasedAt));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PersonalEnvelope>> ReadEnvelopesAsync(string subjectId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(subjectId, "N", out var personId))
            throw new ArgumentException("The subject id is not a person id.", nameof(subjectId));

        var result = new List<PersonalEnvelope>();
        await using var cmd = dataSource.CreateCommand(_envelopesSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var field = string.Create(CultureInfo.InvariantCulture,
                $"{BodyFieldPrefix}{reader.GetGuid(0):N}.{reader.GetGuid(1):N}.{reader.GetInt32(2)}");
            result.Add(new PersonalEnvelope(
                field,
                reader.GetGuid(3).ToString("D", CultureInfo.InvariantCulture),
                reader.GetFieldValue<byte[]>(4),
                reader.GetFieldValue<byte[]>(5)));
        }

        return result;
    }
}
