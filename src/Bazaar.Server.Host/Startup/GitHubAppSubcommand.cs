using Bazaar.Secrets;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;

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
        // The same sources as the service and migrate, so a managed install's volume file and database mode are seen.
        configuration ??= HostConfigurationSetup.Build(args);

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
            await using var lease = await OperatorDatabase.AcquireAsync(configuration, ct);
            var connectionString = lease.ConnectionString;

            var kek = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], KekRoot(configuration, host.DataRoot), KekOpenMode.OpenExisting, HostKekProviders.All);
            try
            {
                await PostgresGitHubAppKeyImport.ImportAsync(connectionString, kek, agent, credentials, ct);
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
        catch (DataVolumeRefusedException ex)
        {
            await output.WriteLineAsync($"GitHub App import refused: {ex.Message}", ct);
            return DataVolumeRefusedException.ExitCode;
        }
    }

    /// <summary>The root the KEK is under: the boot root of a split install (doc 63 section 5; a managed install keeps the key there, not in the data root), else the data root.</summary>
    private static string KekRoot(IConfiguration configuration, string dataRoot) =>
        configuration[KekComponent.BootRootKey] is { Length: > 0 } boot && !string.IsNullOrWhiteSpace(boot) ? boot : dataRoot;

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
