using Npgsql;

namespace Bazaar.Server.Walkthrough.Postgres;

/// <summary>Reads <c>firstrun_seed</c>, the agent row and <c>gc_message</c> with plain SQL.</summary>
public sealed class PostgresFirstRunSeedReader(NpgsqlDataSource dataSource) : IFirstRunSeedReader
{
    private const string _seedSql = """
        SELECT s.kind, s.entity_id, a.name
        FROM firstrun_seed s
        LEFT JOIN agent a ON s.kind = 'default_agent' AND a.agent_id = s.entity_id
        """;

    private const string _postedSql = "SELECT EXISTS (SELECT 1 FROM gc_message WHERE gc_id = @gc AND author_id = @author)";

    public async Task<FirstRunSeedState> ReadSeedAsync(CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_seedSql);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        Guid? agentId = null, chatId = null;
        string? name = null;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetGuid(1);
            switch (reader.GetString(0))
            {
                case "default_agent":
                    agentId = id;
                    name = reader.IsDBNull(2) ? null : reader.GetString(2);
                    break;
                case "general_gc":
                    chatId = id;
                    break;
            }
        }

        return new FirstRunSeedState(agentId, name, chatId);
    }

    public async Task<bool> HasPostedAsync(Guid chatId, Guid personId, CancellationToken cancellationToken = default)
    {
        await using var cmd = dataSource.CreateCommand(_postedSql);
        cmd.Parameters.AddWithValue("gc", chatId);
        cmd.Parameters.AddWithValue("author", personId);
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }
}
