using Bazaar.Secrets;
using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Server.Identity.GitHubApp;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// <see cref="IGitHubAppRotationRoster"/>: every agent that has a stored App key (an installation-scope secret named
/// <c>github-app.&lt;agent id&gt;</c>, read from <c>secret_record</c> names only), each tested against the operator's test installation and
/// repository (<see cref="RotationPostgresOptions"/>). Names only: no value is read. Staged candidates (<c>github-app.candidate.&lt;agent&gt;</c>)
/// are not Apps and are skipped by the name rule (an agent id has no dot).
/// </summary>
public sealed class PostgresGitHubAppRotationRoster(
    NpgsqlDataSource dataSource,
    long testInstallationId,
    string testRepository,
    IReadOnlyDictionary<string, string> testPermissions) : IGitHubAppRotationRoster
{
    private const string _sql = "SELECT name FROM secret_record WHERE scope_key = $1 AND name LIKE 'github-app.%' ORDER BY name";

    /// <inheritdoc />
    public async Task<IReadOnlyList<GitHubAppRotationSubject>> ListAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = SecretScope.Installation.Key });
        var subjects = new List<GitHubAppRotationSubject>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var agent = reader.GetString(0)[SecretStoreGitHubAppKeyStore.NamePrefix.Length..];
            if (AgentIdText.IsValid(agent))
            {
                subjects.Add(new GitHubAppRotationSubject(agent, testInstallationId, testRepository, testPermissions));
            }
        }

        return subjects;
    }
}

/// <summary>The agent id shape (<c>Bazaar.Secrets.AgentId</c>), without throwing.</summary>
internal static class AgentIdText
{
    public static bool IsValid(string text)
    {
        try
        {
            _ = new AgentId(text);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
