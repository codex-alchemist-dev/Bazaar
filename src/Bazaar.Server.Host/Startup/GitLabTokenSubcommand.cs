using System.Globalization;
using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Postgres;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host gitlab-token import --agent &lt;id&gt; --token-file &lt;path&gt; [--expires &lt;ISO 8601&gt;]</c>: stores one GitLab access token in
/// the secret store (<see cref="SecretStoreGitLabKeyStore"/>, doc 14 "GitLab access tokens"). The agent id <c>owner-merge</c> stores the owner-class merge
/// token. The token is read from a file, never from an argument, so it stays out of shell history. Returns 0 on success and 1 when the input is refused.
/// Nothing is written on refusal, and this never creates a KEK.
/// </summary>
public static class GitLabTokenSubcommand
{
    private const string _usage = "usage: gitlab-token import --agent <id> --token-file <path> [--expires <ISO 8601 time>]";

    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        if (args.Length == 0 || !args[0].Equals("import", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        var agent = Option(args[1..], "--agent");
        var tokenFile = Option(args[1..], "--token-file");
        var expires = Option(args[1..], "--expires");
        if (string.IsNullOrWhiteSpace(agent) || tokenFile is null)
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        DateTimeOffset? expiresAt = null;
        if (expires is not null)
        {
            if (!DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            {
                await output.WriteLineAsync("GitLab token import refused: --expires is not an ISO 8601 time.", ct);
                return 1;
            }

            expiresAt = parsed;
        }

        // The same sources as the service and migrate, so a managed install's volume file and database mode are seen.
        configuration ??= HostConfigurationSetup.Build(args);
        try
        {
            var token = (await File.ReadAllTextAsync(tokenFile, ct)).Trim();
            if (token.Length == 0 || token.Contains('\n', StringComparison.Ordinal))
            {
                throw new ArgumentException("The token file must hold exactly one token.");
            }

            var host = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
            await using var lease = await OperatorDatabase.AcquireAsync(configuration, ct);
            var kek = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], KekRoot(configuration, host.DataRoot), KekOpenMode.OpenExisting, HostKekProviders.All);
            try
            {
                await PostgresGitLabKeyImport.ImportAsync(lease.ConnectionString, kek, agent, new GitLabCredentials(token, expiresAt), ct);
            }
            finally
            {
                (kek as IDisposable)?.Dispose();
            }

            await output.WriteLineAsync($"GitLab token stored in the secret store for {agent}. The token file is unchanged; delete it when you no longer need it.", ct);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or KekMissingException or NotSupportedException or PlatformNotSupportedException or InvalidDataException)
        {
            await output.WriteLineAsync($"GitLab token import refused: {ex.Message}", ct);
            return 1;
        }
        catch (DataVolumeRefusedException ex)
        {
            await output.WriteLineAsync($"GitLab token import refused: {ex.Message}", ct);
            return DataVolumeRefusedException.ExitCode;
        }
    }

    private static string KekRoot(IConfiguration configuration, string dataRoot) =>
        configuration[KekComponent.BootRootKey] is { Length: > 0 } boot && !string.IsNullOrWhiteSpace(boot) ? boot : dataRoot;

    private static string? Option(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
