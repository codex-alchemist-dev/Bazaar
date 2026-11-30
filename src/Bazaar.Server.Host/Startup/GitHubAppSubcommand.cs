using Bazaar.Secrets;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Secrets;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host github-app import --agent &lt;id&gt; --app-id &lt;n&gt; --key-file &lt;path&gt;</c>: validates the App id and PEM key
/// (<see cref="GitHubAppKeyValidation"/>) and stores them in the secret store (<see cref="SecretStoreGitHubAppKeyStore"/>, doc 14 "One secret store"). The host never creates App
/// keys at start, and this never creates a KEK. Returns 0 on success and 1 when the input is refused. Nothing is written on refusal.
/// </summary>
public static class GitHubAppSubcommand
{
    private const string _usage = "usage: github-app import --agent <id> --app-id <n> --key-file <path>";

    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        configuration ??= new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("BAZAAR__")
            .AddKekHostConfig()
            .Build();

        if (args.Length == 0 || !args[0].Equals("import", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        var agent = Option(args[1..], "--agent");
        var appId = Option(args[1..], "--app-id");
        var keyFile = Option(args[1..], "--key-file");
        if (string.IsNullOrWhiteSpace(agent) || appId is null || keyFile is null)
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        try
        {
            var pem = await File.ReadAllTextAsync(keyFile, ct);
            var host = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
            var credentials = new GitHubAppCredentials(GitHubAppKeyValidation.ParseAppId(appId), GitHubAppKeyValidation.ValidatePrivateKeyPem(pem));
            var connectionString = await new BootstrapSecretResolver().ResolveAsync(host.DatabaseConnectionReference, ct);

            var kek = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], host.DataRoot, KekOpenMode.OpenExisting, HostKekProviders.All);
            try
            {
                await using var dataSource = NpgsqlDataSource.Create(connectionString);
                var audit = new PostgresAuditLog(dataSource);
                var store = new SecretStore(
                    kek,
                    new PostgresSecretRecordRepository(dataSource),
                    new PostgresAgentRegistry(dataSource, audit, TimeProvider.System),
                    new IdentitySecretPolicy(StaticSecretPolicy.DenyAll),
                    new AuditLogSecretSink(audit),
                    TimeProvider.System);
                await new SecretStoreGitHubAppKeyStore(store).SetAppAsync(agent, credentials, ct);
            }
            finally
            {
                (kek as IDisposable)?.Dispose();
            }

            await output.WriteLineAsync($"GitHub App {appId} stored in the secret store for agent {agent}. The key file is unchanged; delete it when you no longer need it.", ct);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or KekMissingException or NotSupportedException or PlatformNotSupportedException or InvalidDataException)
        {
            await output.WriteLineAsync($"GitHub App import refused: {ex.Message}", ct);
            return 1;
        }
    }

    private static string? Option(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }

        return null;
    }
}
