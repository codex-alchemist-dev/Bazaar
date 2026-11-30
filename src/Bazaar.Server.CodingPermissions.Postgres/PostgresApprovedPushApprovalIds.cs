using Npgsql;

namespace Bazaar.Server.CodingPermissions.Postgres;

/// <summary>One read-only query over the <c>approval</c> table (migration 0011). Server's <c>IApprovalStore</c> has no query method and is left as it is.</summary>
public sealed class PostgresApprovedPushApprovalIds : IApprovedPushApprovalIds
{
    private const int _maxCandidates = 8;

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Creates the source.</summary>
    public PostgresApprovedPushApprovalIds(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Guid>> FindIdsAsync(
        string agentId, Guid sessionId, string tool, byte[] argsHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var utc = now.ToUniversalTime();
        await using var cmd = _dataSource.CreateCommand(
            "SELECT id FROM approval WHERE status = 'approved' AND agent_id = $1 AND session_id = $2 AND tool = $3 " +
            "AND args_hash = $4 AND expires_at > $5 ORDER BY expires_at, id LIMIT " + _maxCandidates);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = tool });
        cmd.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = argsHash });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero) });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetFieldValue<Guid>(0));
        }

        return ids;
    }
}

/// <summary>Candidates when no Postgres data source is bound: none, so no grant can be found and a hard-tainted push stays at "needs approval".</summary>
internal sealed class NoApprovedPushApprovalIds : IApprovedPushApprovalIds
{
    /// <summary>The shared instance.</summary>
    public static NoApprovedPushApprovalIds Instance { get; } = new();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Guid>> FindIdsAsync(string agentId, Guid sessionId, string tool, byte[] argsHash, DateTimeOffset now, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<Guid>>([]);
}
