using System.Globalization;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstanceBundle;

/// <summary>
/// The operator command <c>instance</c> (docs/design/33-backup-dr-and-export.md, "Local instance bundle" [PROPOSED]):
/// <c>instance backup --to &lt;folder&gt;</c> and <c>instance restore --from &lt;folder&gt; --kek &lt;keys folder&gt;</c>. Contributed through
/// <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3), so it runs before the service graph and registers no route or job.
/// </summary>
public sealed class InstanceBundleModule : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: instance backup --to <new folder> | instance export --to <new folder> --wal <WAL archive folder> [--archive-timeout-seconds N] | instance restore --from <bundle folder> --kek <escrowed keys folder> [--wal <WAL archive folder>] [--target-time <UTC>]";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "instance-bundle",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["host:subcommand:instance"],
        Description: "Operator commands instance backup, instance export and instance restore: a local, verified bundle of a managed install, its export with the WAL tail, and the restore into empty folders.",
        Tags: ["backup", "operator"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "instance";

    /// <inheritdoc />
    public string Summary => "instance backup|export --to <folder> | instance restore --from <folder> --kek <folder> [--wal <folder>] [--target-time <UTC>]: local instance bundle (doc 33, PROPOSED).";

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
    }

    /// <inheritdoc />
    public Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return RunAsync(args, context.Output, context.Configuration, context.Database, new SystemProcessRunner(), TimeProvider.System, ct);
    }

    /// <summary>Runs the command. Exposed for tests, which pass their own process runner and database opener.</summary>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        IConfiguration configuration,
        IHostSubcommandDatabase database,
        IProcessRunner processes,
        TimeProvider time,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(database);

        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
        var options = verb is "backup" or "restore" or "export" ? Options(args[1..]) : null;
        var (required, optional) = verb switch
        {
            "backup" => (new[] { "--to" }, Array.Empty<string>()),
            "export" => (["--to", "--wal"], ["--archive-timeout-seconds"]),
            _ => (["--from", "--kek"], ["--wal", "--target-time"]),
        };
        if (options is null || required.Any(key => !options.ContainsKey(key)) || options.Keys.Any(key => !required.Contains(key, StringComparer.OrdinalIgnoreCase) && !optional.Contains(key, StringComparer.OrdinalIgnoreCase)))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        DateTimeOffset? targetTime = null;
        if (options.TryGetValue("--target-time", out var targetText))
        {
            if (!DateTimeOffset.TryParse(targetText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                await output.WriteLineAsync("instance restore refused: --target-time is not a date and time (use UTC, for example 2026-12-12T17:30:00Z).".AsMemory(), ct);
                return 1;
            }

            targetTime = parsed;
        }

        var archiveTimeout = TimeSpan.FromSeconds(60);
        if (options.TryGetValue("--archive-timeout-seconds", out var timeoutText))
        {
            if (!int.TryParse(timeoutText, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 3600)
            {
                await output.WriteLineAsync("instance export refused: --archive-timeout-seconds must be 1 to 3600.".AsMemory(), ct);
                return 1;
            }

            archiveTimeout = TimeSpan.FromSeconds(seconds);
        }

        var (paths, refusal) = InstancePaths.Resolve(configuration);
        if (paths is null)
        {
            await output.WriteLineAsync($"instance {verb} refused: {refusal}".AsMemory(), ct);
            return 1;
        }

        try
        {
            if (verb == "restore")
            {
                await new InstanceRestore(processes, time, output).RunAsync(
                    paths,
                    options["--from"],
                    options["--kek"],
                    options.TryGetValue("--wal", out var walFolder) || targetTime is not null ? new InstanceRestore.WalOptions(walFolder, targetTime) : null,
                    ct);
            }
            else
            {
                // The full string, password included: a data source hides it. It reaches the tools in the environment only.
                var connectionString = await database.ResolveConnectionStringAsync(ct);
                var export = verb == "export" ? new ExportOptions(options["--wal"], archiveTimeout) : null;
                var bundle = await new InstanceBackup(processes, time, output).RunAsync(paths, connectionString, options["--to"], export, ct);
                if (export is not null)
                {
                    await output.WriteLineAsync($"instance export: bundle {bundle.BundleId} is the migration artifact. Remaining cutover steps are yours: drain turns and stop VMs before the export, verify the restore read-only on the new host, move the KEK by its sealed export, and fence the old instance (doc 33; fencing is not built).".AsMemory(), ct);
                }
            }

            return 0;
        }
        catch (Exception ex) when (ex is InstanceBundleException or HostSubcommandRefusedException or ProcessFailedException or IOException or UnauthorizedAccessException)
        {
            // One safe line: no connection string, no stack trace.
            await output.WriteLineAsync($"instance {verb} refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }

    private static Dictionary<string, string>? Options(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal) || !map.TryAdd(args[i], args[i + 1]))
            {
                return null;
            }
        }

        return map;
    }
}
