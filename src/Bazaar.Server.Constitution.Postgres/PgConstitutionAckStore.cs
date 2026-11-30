using Bazaar.Server.Company.Constitution;
using Npgsql;

namespace Bazaar.Server.Constitution.Postgres;

/// <summary>Postgres <see cref="IConstitutionAckStore"/> over <c>constitution_ack</c> (docs/design/24, Data and interfaces).</summary>
public sealed class PgConstitutionAckStore(NpgsqlDataSource dataSource) : IConstitutionAckStore
{
    /// <inheritdoc />
    public async Task<bool> RecordAsync(ConstitutionAck ack, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ack);
        await using var cmd = dataSource.CreateCommand(
            """
            INSERT INTO constitution_ack (soul_id, soul_version, constitution_commit, acked_at)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (soul_id, soul_version, constitution_commit) DO NOTHING
            """);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ack.SoulId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = ack.SoulVersion });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ack.ConstitutionCommit });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = ack.AckedAt });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<ConstitutionAck?> GetLatestAsync(Guid soulId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            """
            SELECT soul_version, constitution_commit, acked_at
            FROM constitution_ack
            WHERE soul_id = $1
            ORDER BY acked_at DESC, soul_version DESC
            LIMIT 1
            """);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = soulId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new ConstitutionAck(soulId, reader.GetInt32(0), reader.GetString(1).Trim(), reader.GetFieldValue<DateTimeOffset>(2));
    }
}
