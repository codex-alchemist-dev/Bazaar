using Bazaar.Server.DataVolume;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Rewrap;
using Bazaar.Server.Secrets;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// <c>Bazaar.Server.Host kek rewrap --from file|dpapi</c>: moves every live GC person key, Soul DEK, secret scope key and sealed-scope key header from the source KEK to the configured
/// <c>Bazaar:Identity:KekProvider</c> (doc 14). Run it with the host stopped, then start the host. The source key file is not
/// deleted. Returns 0 when every live row opens under the target, and 1 otherwise.
/// </summary>
public static class KekSubcommand
{
    private const string _usage = "usage: kek rewrap --from file|dpapi";

    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        // The same sources as the service and migrate, so a managed install's volume file and database mode are seen.
        configuration ??= HostConfigurationSetup.Build(args);

        if (args.Length == 0 || !args[0].Equals("rewrap", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        var from = Option(args[1..], "--from");
        if (from is null)
        {
            await output.WriteLineAsync(_usage, ct);
            return 1;
        }

        try
        {
            var host = configuration.GetSection(BazaarHostOptions.SectionName).Get<BazaarHostOptions>() ?? new BazaarHostOptions();
            await using var lease = await OperatorDatabase.AcquireAsync(configuration, ct);
            await using var dataSource = HostDatabaseProviders.Resolve().CreateDataSource(lease.ConnectionString);

            var source = KekProviderFactory.OpenExisting(from, host.DataRoot, HostKekProviders.All);
            var target = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], host.DataRoot, KekOpenMode.CreateIfMissing, HostKekProviders.All);
            try
            {
                var set = KekRewrapPostgresStores.Create(dataSource, source, target, host.DataRoot);
                var report = await KekRewriter.RunAsync(source, target, set.Stores, set.KeyedStores, set.Audit, ct: ct);

                await output.WriteLineAsync(
                    $"Re-wrap {source.KekId} to {target.KekId}: scanned {report.Scanned}, moved {report.Rewrapped}, "
                    + $"already current {report.AlreadyCurrent}, conflicts {report.Conflicts}, failed {report.Failed.Count}.",
                    ct);
                if (!report.Succeeded)
                {
                    await output.WriteLineAsync("Not complete. Rerun the same command. Failed rows are listed by id in the audit log, never in key material.", ct);
                    return 1;
                }

                await output.WriteLineAsync("Complete. Start the host with identity.kek_provider set to the target. The source key file is kept until you remove it.", ct);
                return 0;
            }
            finally
            {
                (source as IDisposable)?.Dispose();
                (target as IDisposable)?.Dispose();
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or NotSupportedException or PlatformNotSupportedException or InvalidDataException)
        {
            await output.WriteLineAsync($"KEK re-wrap refused: {ex.Message}", ct);
            return 1;
        }
        catch (DataVolumeRefusedException ex)
        {
            await output.WriteLineAsync($"KEK re-wrap refused: {ex.Message}", ct);
            return DataVolumeRefusedException.ExitCode;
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
