using System.Text;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.CredentialBroker.Rotation;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// Durable <see cref="IRotationCandidateLog"/> over <c>broker_rotation_candidate</c>. Rows are never deleted. A candidate that was
/// <c>activated</c> or <c>discarded</c> and is staged again (a pending upload id is reused) starts a new life: its created time is reset.
/// Errors throw, so a rotation never starts on a candidate it could lose.
/// </summary>
/// <remarks>
/// <c>detail</c> is sealed (doc 63 section 9, class A; migration credential_broker/0003): a written row holds it as AES-256-GCM ciphertext and leaves
/// the plain column NULL, and a row from before that migration reads as plain text until the privileged backfill seals it. The seal is bound to the
/// secret class and candidate id, so a moved row fails closed.
/// </remarks>
public sealed class PostgresRotationCandidateLog(NpgsqlDataSource dataSource, TimeProvider time, IColumnSealer sealer) : IRotationCandidateLog
{
    /// <summary>The longest note a candidate may carry (the old plain column's CHECK, kept for the sealed form).</summary>
    public const int MaxDetailLength = 200;

    private const string _upsert = """
        INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at, detail_ct, detail_nonce, detail_key_id)
        VALUES ($1, $2, $3, NULL, $5, $5, $4, $6, $7)
        ON CONFLICT (secret_class, candidate_id) DO UPDATE SET
            created_at = CASE WHEN broker_rotation_candidate.state IN ('activated', 'discarded') AND EXCLUDED.state = 'staged'
                              THEN EXCLUDED.created_at ELSE broker_rotation_candidate.created_at END,
            state = EXCLUDED.state,
            detail = NULL,
            detail_ct = EXCLUDED.detail_ct,
            detail_nonce = EXCLUDED.detail_nonce,
            detail_key_id = EXCLUDED.detail_key_id,
            updated_at = EXCLUDED.updated_at
        """;

    private const string _columns = "secret_class, candidate_id, state, detail, created_at, updated_at, detail_ct, detail_nonce, detail_key_id";

    /// <summary>The seal context of a note: bound to the table, column, the class and candidate id (the row key), so a value cannot be moved.</summary>
    public static ColumnSealContext ContextFor(string rotationClass, string candidateId) =>
        new("broker_rotation_candidate", "detail", rotationClass + "\n" + candidateId, "broker_rotation_candidate");

    /// <summary>How the privileged backfill seals notes written before migration credential_broker/0003. The key is (secret_class, candidate_id).</summary>
    public static CompositeColumnBackfillSpec BackfillSpec { get; } = new(
        "broker_rotation_candidate", ["secret_class", "candidate_id"], "detail", "detail_ct", "detail_nonce", "detail_key_id",
        [],
        (key, _) => ContextFor(key[0], key[1]));

    /// <inheritdoc />
    public async Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rotationClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateId);
        if (detail is { Length: > MaxDetailLength })
        {
            throw new ArgumentException("A candidate note is at most 200 characters.", nameof(detail));
        }

        var sealedDetail = detail is null
            ? (SealedColumnValue?)null
            : await sealer.SealAsync(Encoding.UTF8.GetBytes(detail), ContextFor(rotationClass, candidateId), ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(_upsert);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = rotationClass });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = candidateId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StateText(state) });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedDetail?.Ciphertext.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = time.GetUtcNow().ToUniversalTime() });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = sealedDetail?.Nonce.ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = sealedDetail?.KeyId });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RotationCandidate>> ListOpenAsync(string rotationClass, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rotationClass);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM broker_rotation_candidate WHERE secret_class = $1 AND state IN ('staged', 'testing') ORDER BY created_at, candidate_id");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = rotationClass });
        var rows = new List<RotationCandidate>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(await ReadAsync(reader, ct).ConfigureAwait(false));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<RotationCandidate?> GetLatestActivatedAsync(string rotationClass, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rotationClass);
        await using var cmd = dataSource.CreateCommand(
            $"SELECT {_columns} FROM broker_rotation_candidate WHERE secret_class = $1 AND state = 'activated' ORDER BY updated_at DESC LIMIT 1");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = rotationClass });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await ReadAsync(reader, ct).ConfigureAwait(false) : null;
    }

    private async Task<RotationCandidate> ReadAsync(NpgsqlDataReader reader, CancellationToken ct)
    {
        var rotationClass = reader.GetString(0);
        var candidateId = reader.GetString(1);
        string? detail;
        if (reader.IsDBNull(6))
        {
            // A plain note from before the seal migration (or none), until the backfill seals it.
            detail = reader.IsDBNull(3) ? null : reader.GetString(3);
        }
        else
        {
            var value = new SealedColumnValue(reader.GetFieldValue<byte[]>(6), reader.GetFieldValue<byte[]>(7), reader.GetGuid(8));
            detail = Encoding.UTF8.GetString(await sealer.OpenAsync(value, ContextFor(rotationClass, candidateId), ct).ConfigureAwait(false));
        }

        return new RotationCandidate(
            rotationClass, candidateId, ParseState(reader.GetString(2)), detail, reader.GetFieldValue<DateTimeOffset>(4), reader.GetFieldValue<DateTimeOffset>(5));
    }

    private static string StateText(RotationCandidateState state) => state switch
    {
        RotationCandidateState.Staged => "staged",
        RotationCandidateState.Testing => "testing",
        RotationCandidateState.Activated => "activated",
        RotationCandidateState.Discarded => "discarded",
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    private static RotationCandidateState ParseState(string text) => text switch
    {
        "staged" => RotationCandidateState.Staged,
        "testing" => RotationCandidateState.Testing,
        "activated" => RotationCandidateState.Activated,
        "discarded" => RotationCandidateState.Discarded,
        _ => throw new InvalidOperationException("Unknown rotation candidate state."),
    };
}
