using System.Globalization;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Portability.Personal;
using Npgsql;

namespace Bazaar.Server.Council.Postgres;

/// <summary>
/// Council's read side for the personal-field export (doc 14, doc 10): the sealed ballot reasoning in <c>council_ballot</c> and
/// <c>council_ballot_ver</c>, and the sealed <c>council.reason</c> event payloads in <c>gc_event.payload_ct</c>. All are sealed under the
/// voter's <c>person_key</c> by <see cref="ICouncilReasoningCipher"/>. The event payload is the self-describing <see cref="CouncilSealedBlob"/>
/// (format byte, nonce, ciphertext) with the key id in <c>gc_event.key_id</c>; the envelope here carries that blob unpacked into nonce and
/// ciphertext. Field names: <c>council.ballot_reasoning.&lt;vote&gt;.&lt;phase&gt;</c>, <c>council.ballot_version_reasoning.&lt;vote&gt;.&lt;phase&gt;.&lt;seq&gt;</c>
/// and <c>gc.event_payload.&lt;gc&gt;.&lt;seq&gt;</c>. The voter is the subject, so no voter text appears. Read-only; it only opens.
/// </summary>
public sealed class CouncilPersonalFieldContributor(NpgsqlDataSource dataSource, ICouncilReasoningCipher cipher) : IPersonalFieldContributor
{
    /// <summary>The field-name prefix of the sealed ballot reasoning.</summary>
    public const string BallotPrefix = "council.ballot_reasoning.";

    /// <summary>The field-name prefix of a sealed ballot version's reasoning.</summary>
    public const string BallotVersionPrefix = "council.ballot_version_reasoning.";

    /// <summary>The field-name prefix of a sealed <c>council.reason</c> event payload.</summary>
    public const string EventPayloadPrefix = "gc.event_payload.";

    private const string _ballotsSql = """
        SELECT b.vote_id, b.phase, b.reasoning_key_id, b.reasoning_nonce, b.reasoning_ct
        FROM person_key k
        JOIN council_ballot b ON b.reasoning_key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY b.vote_id, b.phase
        """;

    private const string _versionsSql = """
        SELECT b.vote_id, b.phase, b.seq, b.reasoning_key_id, b.reasoning_nonce, b.reasoning_ct
        FROM person_key k
        JOIN council_ballot_ver b ON b.reasoning_key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
        ORDER BY b.vote_id, b.phase, b.seq
        """;

    private const string _eventsSql = """
        SELECT e.gc_id, e.seq, e.key_id, e.payload_ct
        FROM person_key k
        JOIN gc_event e ON e.key_id = k.key_id
        WHERE k.person_id = $1
          AND k.destroyed_at IS NULL
          AND e.kind = 'council.reason'
          AND e.payload_ct IS NOT NULL
        ORDER BY e.gc_id, e.seq
        """;

    /// <inheritdoc />
    public string Area => "council";

    /// <inheritdoc />
    public bool Owns(string field) =>
        field.StartsWith(BallotPrefix, StringComparison.Ordinal)
        || field.StartsWith(BallotVersionPrefix, StringComparison.Ordinal)
        || field.StartsWith(EventPayloadPrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContributedEnvelope>> ReadEnvelopesAsync(Guid personId, CancellationToken ct)
    {
        var result = new List<ContributedEnvelope>();
        await using (var cmd = dataSource.CreateCommand(_ballotsSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                result.Add(new ContributedEnvelope(
                    string.Create(CultureInfo.InvariantCulture, $"{BallotPrefix}{r.GetGuid(0):N}.{r.GetString(1)}"),
                    r.GetGuid(2), r.GetFieldValue<byte[]>(3), r.GetFieldValue<byte[]>(4)));
            }
        }

        await using (var cmd = dataSource.CreateCommand(_versionsSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                result.Add(new ContributedEnvelope(
                    string.Create(CultureInfo.InvariantCulture, $"{BallotVersionPrefix}{r.GetGuid(0):N}.{r.GetString(1)}.{r.GetInt32(2)}"),
                    r.GetGuid(3), r.GetFieldValue<byte[]>(4), r.GetFieldValue<byte[]>(5)));
            }
        }

        await using (var cmd = dataSource.CreateCommand(_eventsSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = personId });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var keyId = r.GetGuid(2);
                // The stored blob is the council's own format; Unpack throws on anything else, so the export fails closed.
                var unpacked = CouncilSealedBlob.Unpack(r.GetFieldValue<byte[]>(3), keyId);
                result.Add(new ContributedEnvelope(
                    string.Create(CultureInfo.InvariantCulture, $"{EventPayloadPrefix}{r.GetGuid(0):N}.{r.GetInt64(1)}"),
                    keyId, unpacked.Nonce, unpacked.Ciphertext));
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<string?> DecryptAsync(Guid personId, ContributedEnvelope envelope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        // The cipher takes the voter as a person id in its D text form; the key id, not the voter, selects the key. A destroyed key throws.
        return await cipher.OpenAsync(
            personId.ToString("D", CultureInfo.InvariantCulture),
            new ReasoningCiphertext(envelope.KeyId, envelope.Ciphertext, envelope.Nonce),
            ct).ConfigureAwait(false);
    }
}
