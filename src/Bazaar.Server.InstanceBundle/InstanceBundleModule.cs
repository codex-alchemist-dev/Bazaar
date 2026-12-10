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
    private const string _usage = "usage: instance backup --to <new folder> | instance restore --from <bundle folder> --kek <escrowed keys folder>";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "instance-bundle",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["host:subcommand:instance"],
        Description: "Operator commands instance backup and instance restore: a local, verified bundle of a managed install and its restore into empty folders.",
        Tags: ["backup", "operator"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "instance";

    /// <inheritdoc />
    public string Summary => "instance backup --to <folder> | instance restore --from <folder> --kek <folder>: local instance bundle (doc 33, PROPOSED).";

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

        if (args.Length == 0 || (!args[0].Equals("backup", StringComparison.OrdinalIgnoreCase) && !args[0].Equals("restore", StringComparison.OrdinalIgnoreCase)))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        var backup = args[0].Equals("backup", StringComparison.OrdinalIgnoreCase);
        var options = Options(args[1..]);
        var primary = backup ? "--to" : "--from";
        if (options is null || !options.TryGetValue(primary, out var folder) || (!backup && !options.ContainsKey("--kek")) || options.Count != (backup ? 1 : 2))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        var (paths, refusal) = InstancePaths.Resolve(configuration);
        if (paths is null)
        {
            await output.WriteLineAsync($"instance {args[0]} refused: {refusal}".AsMemory(), ct);
            return 1;
        }

        try
        {
            if (backup)
            {
                // The full string, password included: a data source hides it. It reaches pg_basebackup in the environment only.
                var connectionString = await database.ResolveConnectionStringAsync(ct);
                await new InstanceBackup(processes, time, output).RunAsync(paths, connectionString, folder, ct);
            }
            else
            {
                await new InstanceRestore(processes, time, output).RunAsync(paths, folder, options["--kek"], ct);
            }

            return 0;
        }
        catch (Exception ex) when (ex is InstanceBundleException or HostSubcommandRefusedException or ProcessFailedException or IOException or UnauthorizedAccessException)
        {
            // One safe line: no connection string, no stack trace.
            await output.WriteLineAsync($"instance {args[0]} refused: {ex.Message}".AsMemory(), ct);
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
