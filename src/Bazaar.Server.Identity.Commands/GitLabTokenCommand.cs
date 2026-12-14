using System.Globalization;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Commands;

/// <summary>
/// <c>Bazaar.Server.Host gitlab-token import --agent &lt;id&gt; --token-file &lt;path&gt; [--expires &lt;ISO 8601&gt;]</c>: stores one GitLab access token in
/// the secret store (<see cref="SecretStoreGitLabKeyStore"/>, doc 14 "GitLab access tokens"). The agent id <c>owner-merge</c> stores the owner-class merge
/// token. The token is read from a file, never from an argument, so it stays out of shell history. Returns 0 on success and 1 when the input is refused.
/// Nothing is written on refusal, and this never creates a KEK. Contributed through <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// </summary>
public sealed class GitLabTokenCommand : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: gitlab-token import --agent <id> --token-file <path> [--expires <ISO 8601 time>]";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-command-gitlab-token",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["identity", "identity-kek"],
        Provides: ["host:subcommand:gitlab-token"],
        Description: "Operator command gitlab-token import: stores one GitLab access token in the secret store, read from a file.",
        Tags: ["identity", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "gitlab-token";

    /// <inheritdoc />
    public string Summary => "gitlab-token import --agent <id> --token-file <path> [--expires <ISO 8601>]: store a GitLab access token in the secret store (doc 14).";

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
        var tokenFile = CommandSupport.Option(args[1..], "--token-file");
        var expires = CommandSupport.Option(args[1..], "--expires");
        if (string.IsNullOrWhiteSpace(agent) || tokenFile is null)
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        DateTimeOffset? expiresAt = null;
        if (expires is not null)
        {
            if (!DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                await output.WriteLineAsync("GitLab token import refused: --expires is not an ISO 8601 time.".AsMemory(), ct);
                return 1;
            }

            expiresAt = parsed;
        }

        try
        {
            var token = (await File.ReadAllTextAsync(tokenFile, ct)).Trim();
            if (token.Length == 0 || token.Contains('\n', StringComparison.Ordinal))
            {
                throw new ArgumentException("The token file must hold exactly one token.");
            }

            var dataSource = await context.Database.OpenCurrentAsync(ct);
            var kek = CommandSupport.OpenConfiguredKek(context);
            try
            {
                await PostgresGitLabKeyImport.ImportAsync(dataSource, kek, agent, new GitLabCredentials(token, expiresAt), ct);
            }
            finally
            {
                (kek as IDisposable)?.Dispose();
            }

            await output.WriteLineAsync($"GitLab token stored in the secret store for {agent}. The token file is unchanged; delete it when you no longer need it.".AsMemory(), ct);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or KekMissingException or NotSupportedException or PlatformNotSupportedException or InvalidDataException or HostSubcommandRefusedException)
        {
            await output.WriteLineAsync($"GitLab token import refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }
}
