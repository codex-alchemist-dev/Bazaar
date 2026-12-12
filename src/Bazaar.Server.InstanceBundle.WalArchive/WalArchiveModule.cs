using Bazaar.Host.Subcommands;
using Bazaar.Server.Components.Backup.Archiving;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstanceBundle.WalArchive;

/// <summary>
/// The operator command <c>wal-archive</c> (docs/design/33-backup-dr-and-export.md, "Live WAL archive, offsite run and instance export" [PROPOSED]).
/// It is the managed cluster's <c>archive_command</c>: <c>wal-archive --source &lt;path&gt; --name &lt;file&gt; --to &lt;archive folder&gt;</c> copies one segment
/// with <see cref="WalArchiver"/> and exits non-zero on any doubt, so PostgreSQL keeps the segment and retries. <c>wal-archive status --to &lt;folder&gt;</c>
/// prints what the archive holds. It reads no database and no secret.
/// </summary>
public sealed class WalArchiveModule : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: wal-archive --source <path> --name <file> --to <archive folder> | wal-archive status --to <archive folder>";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "wal-archive",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["host:subcommand:wal-archive"],
        Description: "Operator command wal-archive: the archive_command of the managed cluster. Copies one write-ahead log segment into an archive folder, verified, never overwriting.",
        Tags: ["backup", "operator"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "wal-archive";

    /// <inheritdoc />
    public string Summary => "wal-archive --source <path> --name <file> --to <folder>: the managed cluster's archive_command (doc 33, PROPOSED).";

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
        return RunAsync(args, context.Output, ct);
    }

    /// <summary>Runs the command. Exposed for tests.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);

        var status = args.Length > 0 && args[0].Equals("status", StringComparison.OrdinalIgnoreCase);
        var options = Options(status ? args[1..] : args);
        if (options is null || !options.TryGetValue("--to", out var to) || (!status && (!options.TryGetValue("--source", out _) || !options.TryGetValue("--name", out _))) || options.Count != (status ? 1 : 3))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 64;
        }

        try
        {
            if (status)
            {
                var (count, newest) = Inspect(to);
                await output.WriteLineAsync($"wal-archive: {count} segments; newest {newest ?? "none"}".AsMemory(), ct);
                return 0;
            }

            await WalArchiver.ArchiveAsync(options["--source"], to, options["--name"], ct);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // One safe line for the server log; the non-zero exit makes PostgreSQL keep the segment and retry.
            await output.WriteLineAsync($"wal-archive refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }

    /// <summary>Counts the finished segments in an archive folder and names the newest. Partial copies and history files are not segments.</summary>
    internal static (int Count, string? Newest) Inspect(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return (0, null);
        }

        var names = Directory.EnumerateFiles(folder)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => name.Length == 24 && name.All(char.IsAsciiHexDigitUpper))
            .Order(StringComparer.Ordinal)
            .ToList();
        return (names.Count, names.Count == 0 ? null : names[^1]);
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
