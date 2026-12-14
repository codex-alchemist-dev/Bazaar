using System.Data.Common;
using Bazaar.Secrets;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Security.Audit.Db;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Stores one GitHub App's id and private key in the one secret store (doc 14 "One secret store"), for the operator's
/// <c>github-app import</c> command. It opens its own short-lived store over the given connection string and KEK, so the host keeps no
/// database code of its own. Nothing is written when the store refuses.
/// </summary>
public static class PostgresGitHubAppKeyImport
{
    /// <summary>Writes the credentials as the installation-scope secret <c>github-app.&lt;agent&gt;</c>, audited like any other store write.</summary>
    public static async Task ImportAsync(string connectionString, IKekProvider kek, string agentId, GitHubAppCredentials credentials, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(kek);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(credentials);

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await ImportAsync(dataSource, kek, agentId, credentials, ct).ConfigureAwait(false);
    }

    /// <summary>The same write over a data source the caller owns (the host subcommand database port), which this method does not dispose.</summary>
    public static async Task ImportAsync(DbDataSource source, IKekProvider kek, string agentId, GitHubAppCredentials credentials, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(kek);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(credentials);

        var dataSource = (NpgsqlDataSource)source;
        var audit = new PostgresAuditLog(dataSource);
        var store = new SecretStore(
            kek,
            new PostgresSecretRecordRepository(dataSource),
            new PostgresAgentRegistry(dataSource, audit, TimeProvider.System),
            new IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
            new AuditLogSecretSink(audit),
            TimeProvider.System);
        await new SecretStoreGitHubAppKeyStore(store).SetAppAsync(agentId, credentials, ct).ConfigureAwait(false);
    }
}
