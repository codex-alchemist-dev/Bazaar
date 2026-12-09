using Bazaar.Server.Host.Composition;
using Bazaar.Server.Hosting;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Postgres;
using Bazaar.Server.SealedStorage;
using Bazaar.Server.Secrets;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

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
        configuration ??= new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("BAZAAR__")
            .AddKekHostConfig()
            .Build();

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
            var connectionString = await new BootstrapSecretResolver().ResolveAsync(host.DatabaseConnectionReference, ct);
            await using var dataSource = NpgsqlDataSource.Create(connectionString);

            var source = KekProviderFactory.OpenExisting(from, host.DataRoot, HostKekProviders.All);
            var target = KekProviderFactory.Create(configuration[KekComponent.KekProviderKey], host.DataRoot, KekOpenMode.CreateIfMissing, HostKekProviders.All);
            try
            {
                var auditLog = new PostgresAuditLog(dataSource);
                List<IKekKeyedRewrapStore> keyedStores = [new Bazaar.Server.Secrets.Postgres.PostgresSecretScopeKeyRewrapStore(dataSource)];
                var sealedRoot = Path.Combine(host.DataRoot, "sealed");
                if (Directory.Exists(sealedRoot))
                {
                    // Sealed scopes (doc 61 WP9): every scope's key header moves with the rest; their data files are not touched.
                    var sealAudit = new HostSealAuditSink(
                        new ServiceCollection().AddSingleton<IAuditLog>(auditLog).BuildServiceProvider(),
                        NullLogger<HostSealAuditSink>.Instance);
                    keyedStores.Add(new SealedScopeRewrapStore(sealedRoot, source, target, new FileSealAnchor(Path.Combine(host.DataRoot, "sealed-anchor")), sealAudit));
                }

                var report = await KekRewriter.RunAsync(
                    source,
                    target,
                    [new PostgresKekRewrapStore(dataSource), new PostgresSoulDekRewrapStore(dataSource)],
                    keyedStores,
                    new AuditLogKekSink(auditLog, "kek-rewrap"),
                    ct: ct);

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
