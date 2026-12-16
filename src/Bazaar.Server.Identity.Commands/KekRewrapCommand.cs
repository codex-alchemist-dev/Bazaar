using Bazaar.Host.Subcommands;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Rewrap;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Commands;

/// <summary>
/// <c>Bazaar.Server.Host kek rewrap --from file|dpapi</c>: moves every live GC person key, Soul DEK, secret scope key and sealed-scope key header from the source KEK to the configured
/// <c>Bazaar:Identity:KekProvider</c> (doc 14). Run it with the host stopped, then start the host. The source key file is not
/// deleted. Returns 0 when every live row opens under the target, and 1 otherwise. Contributed through <see cref="IHostSubcommand"/>
/// (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// </summary>
public sealed class KekRewrapCommand : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: kek rewrap --from file|dpapi";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-command-kek",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["identity-kek"],
        Provides: ["host:subcommand:kek"],
        Description: "Operator command kek rewrap: moves every wrapped key from the source KEK to the configured one.",
        Tags: ["identity", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "kek";

    /// <inheritdoc />
    public string Summary => "kek rewrap --from file|dpapi: move every wrapped key to the configured KEK provider (doc 14).";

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
        if (args.Length == 0 || !args[0].Equals("rewrap", StringComparison.OrdinalIgnoreCase) || CommandSupport.Option(args[1..], "--from") is not { } from)
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        try
        {
            var configuration = context.Configuration;
            var dataRoot = configuration[KekComponent.DataRootKey] ?? string.Empty;
            var dataSource = await context.Database.OpenCurrentAsync(ct);
            var registrations = CommandSupport.KekRegistrations(context.Components, configuration);

            var source = KekProviderFactory.OpenExisting(from, dataRoot, registrations);
            var target = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], dataRoot, KekOpenMode.CreateIfMissing, registrations);
            try
            {
                var set = KekRewrapPostgresStores.Create(dataSource, source, target, dataRoot);
                var report = await KekRewriter.RunAsync(source, target, set.Stores, set.KeyedStores, set.Audit, ct: ct);

                await output.WriteLineAsync(
                    $"Re-wrap {source.KekId} to {target.KekId}: scanned {report.Scanned}, moved {report.Rewrapped}, "
                    + $"already current {report.AlreadyCurrent}, conflicts {report.Conflicts}, failed {report.Failed.Count}.".AsMemory(),
                    ct);
                if (!report.Succeeded)
                {
                    await output.WriteLineAsync("Not complete. Rerun the same command. Failed rows are listed by id in the audit log, never in key material.".AsMemory(), ct);
                    return 1;
                }

                await output.WriteLineAsync("Complete. Start the host with identity.kek_provider set to the target. The source key file is kept until you remove it.".AsMemory(), ct);
                return 0;
            }
            finally
            {
                (source as IDisposable)?.Dispose();
                (target as IDisposable)?.Dispose();
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or NotSupportedException or PlatformNotSupportedException or InvalidDataException or HostSubcommandRefusedException)
        {
            await output.WriteLineAsync($"KEK re-wrap refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }
}
