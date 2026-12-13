using Bazaar.Secrets;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Security.Audit.Db;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Stores one GitLab access token in the one secret store (doc 14 "One secret store"), for the operator's
/// <c>gitlab-token import</c> command. It opens its own short-lived store over the given connection string and KEK, so the host keeps no
/// database code of its own. Nothing is written when the store refuses.
/// </summary>
public static class PostgresGitLabKeyImport
{
    /// <summary>Writes the credentials as the installation-scope secret <c>gitlab-token.&lt;agent&gt;</c>, audited like any other store write.</summary>
    public static async Task ImportAsync(string connectionString, IKekProvider kek, string agentId, GitLabCredentials credentials, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(kek);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        ArgumentNullException.ThrowIfNull(credentials);

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var audit = new PostgresAuditLog(dataSource);
        var store = new SecretStore(
            kek,
            new PostgresSecretRecordRepository(dataSource),
            new PostgresAgentRegistry(dataSource, audit, TimeProvider.System),
            new IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
            new AuditLogSecretSink(audit),
            TimeProvider.System);
        await new SecretStoreGitLabKeyStore(store).SetTokenAsync(agentId, credentials, ct).ConfigureAwait(false);
    }
}
