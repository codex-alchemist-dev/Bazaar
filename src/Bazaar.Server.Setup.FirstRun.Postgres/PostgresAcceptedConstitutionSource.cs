using Bazaar.Server.Company.Constitution;
using Npgsql;

namespace Bazaar.Server.Setup.FirstRun.Postgres;

/// <summary>
/// The Constitution commit in force: the commit of the owner's newest acceptance in <c>constitution_acceptance</c>, the table this
/// project owns. It is the source the Constitution module's per-Soul acknowledgement and activation gate compare against (doc 24).
/// With no acceptance there is no commit, and no Soul can be active.
/// </summary>
public sealed class PostgresAcceptedConstitutionSource(NpgsqlDataSource dataSource) : IAcceptedConstitutionSource
{
    private const string _sql = "SELECT commit_sha FROM constitution_acceptance ORDER BY accepted_at DESC, commit_sha DESC LIMIT 1";

    /// <inheritdoc />
    public async Task<string?> GetAcceptedCommitAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string commit ? commit.Trim() : null;
    }
}
