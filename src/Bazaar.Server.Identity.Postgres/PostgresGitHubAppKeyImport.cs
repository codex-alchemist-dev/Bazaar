using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Postgres;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// One-shot write of a GitHub App into the sealed Postgres store, for the operator import command. It opens its own data source over
/// the connection string and the existing KEK, stores the App for the agent, and releases the data source.
/// </summary>
public static class PostgresGitHubAppKeyImport
{
    /// <summary>Seals and stores the App for the agent, retiring any earlier record for that agent.</summary>
    public static async ValueTask SetAppAsync(
        string connectionString,
        IKekProvider kek,
        string agentId,
        GitHubAppCredentials credentials,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(kek);

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var store = new SealedGitHubAppKeyStore(kek, new PostgresSoulDekStore(dataSource), new PostgresGitHubAppCredentialRows(dataSource));
        await store.SetAppAsync(agentId, credentials, cancellationToken).ConfigureAwait(false);
    }
}
