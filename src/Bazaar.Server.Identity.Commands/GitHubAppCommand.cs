using Bazaar.Host.Subcommands;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Commands;

/// <summary>
/// <c>Bazaar.Server.Host github-app import --agent &lt;id&gt; --app-id &lt;n&gt; --key-file &lt;path&gt;</c>: validates the App id and PEM key
/// (<see cref="GitHubAppKeyValidation"/>) and stores them in the secret store (<see cref="SecretStoreGitHubAppKeyStore"/>, doc 14 "One secret store").
/// The host never creates App keys at start, and this never creates a KEK. Returns 0 on success and 1 when the input is refused. Nothing is written on
/// refusal. Contributed through <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// </summary>
public sealed class GitHubAppCommand : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: github-app import --agent <id> --app-id <n> --key-file <path>";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-command-github-app",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["identity", "identity-kek"],
        Provides: ["host:subcommand:github-app"],
        Description: "Operator command github-app import: validates a GitHub App id and private key and stores them in the secret store.",
        Tags: ["identity", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "github-app";

    /// <inheritdoc />
    public string Summary => "github-app import --agent <id> --app-id <n> --key-file <path>: store a GitHub App key in the secret store (doc 14).";

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
    }

    /// <inheritdoc />
    public async Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        var output = context.Output;
        if (args.Length == 0 || !args[0].Equals("import", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        var agent = CommandSupport.Option(args[1..], "--agent");
        var appId = CommandSupport.Option(args[1..], "--app-id");
        var keyFile = CommandSupport.Option(args[1..], "--key-file");
        if (string.IsNullOrWhiteSpace(agent) || appId is null || keyFile is null)
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        try
        {
            var pem = await File.ReadAllTextAsync(keyFile, ct);
            var credentials = new GitHubAppCredentials(GitHubAppKeyValidation.ParseAppId(appId), GitHubAppKeyValidation.ValidatePrivateKeyPem(pem));
            var dataSource = await context.Database.OpenCurrentAsync(ct);
            var kek = CommandSupport.OpenConfiguredKek(context);
            try
            {
                await PostgresGitHubAppKeyImport.ImportAsync(dataSource, kek, agent, credentials, ct);
            }
            finally
            {
                (kek as IDisposable)?.Dispose();
            }

            await output.WriteLineAsync($"GitHub App {appId} stored in the secret store for agent {agent}. The key file is unchanged; delete it when you no longer need it.".AsMemory(), ct);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or KekMissingException or NotSupportedException or PlatformNotSupportedException or InvalidDataException or HostSubcommandRefusedException)
        {
            await output.WriteLineAsync($"GitHub App import refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }
}
