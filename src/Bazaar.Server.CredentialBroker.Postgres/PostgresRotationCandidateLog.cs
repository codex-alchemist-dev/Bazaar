using Bazaar.Server.CredentialBroker.Rotation;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres;

/// <summary>
/// Durable <see cref="IRotationCandidateLog"/> over <c>broker_rotation_candidate</c>. Rows are never deleted. A candidate that was
/// <c>activated</c> or <c>discarded</c> and is staged again (a pending upload id is reused) starts a new life: its created time is reset.
/// Errors throw, so a rotation never starts on a candidate it could lose.
/// </summary>
public sealed class PostgresRotationCandidateLog(NpgsqlDataSource dataSource, TimeProvider time) : IRotationCandidateLog
{
    private const string _upsert = """
        INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at)
        VALUES ($1, $2, $3, $4, $5, $5)
        ON CONFLICT (secret_class, candidate_id) DO UPDATE SET
            created_at = CASE WHEN broker_rotation_candidate.state IN ('activated', 'discarded') AND EXCLUDED.state = 'staged'
                              THEN EXCLUDED.created_at ELSE broker_rotation_candidate.created_at END,
            state = EXCLUDED.state,
            detail = EXCLUDED.detail,
            updated_at = EXCLUDED.updated_at
        """;

    private const string _columns = "secret_class, candidate_id, state, detail, created_at, updated_at";

    /// <inheritdoc />
    public async Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rotationClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateId);
        await using var cmd = dataSource.CreateCommand(_upsert);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = rotationClass });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = candidateId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = StateText(state) });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = detail, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = time.GetUtcNow().ToUniversalTime() });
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
            rows.Add(Read(reader));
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
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    private static RotationCandidate Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        ParseState(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetFieldValue<DateTimeOffset>(4),
        reader.GetFieldValue<DateTimeOffset>(5));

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
