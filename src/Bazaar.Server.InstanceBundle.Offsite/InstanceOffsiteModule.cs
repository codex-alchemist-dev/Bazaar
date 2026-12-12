using System.Globalization;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Components.Backup.Restic;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstanceBundle.Offsite;

/// <summary>
/// The operator command <c>offsite</c> (docs/design/33-backup-dr-and-export.md, "Live WAL archive, offsite run and instance export" [PROPOSED]):
/// <c>offsite push --from &lt;folder&gt; --kind bundle|wal</c>, <c>offsite pull --kind bundle|wal --to &lt;new folder&gt; [--snapshot id]</c> and <c>offsite list</c>.
/// The target comes from <c>Bazaar:Backup:Offsite:*</c>; with no target configured nothing leaves the install and the command refuses.
/// </summary>
public sealed class InstanceOffsiteModule : ICdaxModule, IHostSubcommand
{
    private const string _usage = "usage: offsite push --from <folder> --kind bundle|wal | offsite pull --kind bundle|wal --to <new folder> [--snapshot <id>] | offsite list";
    private const string _bundleTag = "instance-bundle";
    private const string _walTag = "wal-archive";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "instance-offsite",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["host:subcommand:offsite"],
        Description: "Operator command offsite: sends an instance bundle or a WAL archive folder to the configured restic repository, lists snapshots and pulls one back.",
        Tags: ["backup", "operator"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "offsite";

    /// <inheritdoc />
    public string Summary => "offsite push|pull|list: ship an instance bundle or WAL archive to the configured restic repository (doc 33, PROPOSED).";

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
        return RunAsync(args, context.Output, context.Configuration, new SystemProcessRunner(), token => ReadStoredSettingsAsync(context, token), ct);
    }

    /// <summary>
    /// Reads the install-scope <c>backup.offsite_*</c> rows of the settings store (doc 33 settings table). An unreachable database or a missing
    /// table gives an empty map, so the command then reads <c>Bazaar:Backup:Offsite:*</c> alone.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, string>> ReadStoredSettingsAsync(HostSubcommandContext context, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var source = await context.Database.OpenCurrentAsync(ct).ConfigureAwait(false);
            await using var command = source.CreateCommand("SELECT key, value::text FROM setting WHERE scope = 'install' AND scope_id = '' AND key LIKE 'backup.offsite\\_%'");
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var text = reader.GetString(1);
                try
                {
                    using var json = System.Text.Json.JsonDocument.Parse(text);
                    values[reader.GetString(0)] = json.RootElement.ValueKind == System.Text.Json.JsonValueKind.String ? json.RootElement.GetString() ?? string.Empty : text;
                }
                catch (System.Text.Json.JsonException)
                {
                    values[reader.GetString(0)] = text;
                }
            }
        }
        catch (Exception ex) when (ex is HostSubcommandRefusedException or System.Data.Common.DbException or InvalidOperationException)
        {
            // No database yet: configuration alone decides.
        }

        return values;
    }

    /// <summary>Runs the command. Exposed for tests, which pass their own process runner.</summary>
    public static async Task<int> RunAsync(
        string[] args, TextWriter output, IConfiguration configuration, IProcessRunner processes,
        Func<CancellationToken, Task<IReadOnlyDictionary<string, string>>>? storedSettings = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(processes);

        var verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
        var options = verb is "push" or "pull" or "list" ? Options(args[1..]) : null;
        var (required, optional) = verb switch
        {
            "push" => (new[] { "--from", "--kind" }, Array.Empty<string>()),
            "pull" => (["--kind", "--to"], ["--snapshot"]),
            _ => (Array.Empty<string>(), Array.Empty<string>()),
        };
        if (options is null || required.Any(key => !options.ContainsKey(key)) || options.Keys.Any(key => !required.Contains(key, StringComparer.OrdinalIgnoreCase) && !optional.Contains(key, StringComparer.OrdinalIgnoreCase)))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        string? tag = null;
        if (options.TryGetValue("--kind", out var kind))
        {
            tag = kind switch
            {
                "bundle" => _bundleTag,
                "wal" => _walTag,
                _ => null,
            };
            if (tag is null)
            {
                await output.WriteLineAsync("offsite refused: --kind must be bundle or wal.".AsMemory(), ct);
                return 1;
            }
        }

        try
        {
            // Both documented spellings (doc 33): Bazaar:Backup:Offsite:* wins, and the settings-store keys backup.offsite_* fill what it leaves empty.
            var stored = storedSettings is null ? new Dictionary<string, string>() : await storedSettings(ct).ConfigureAwait(false);
            configuration = Merge(configuration, stored);
            var target = await BuildTargetAsync(configuration, processes, ct).ConfigureAwait(false);
            switch (verb)
            {
                case "push":
                    await PushAsync(target, configuration, options["--from"], tag!, output, ct).ConfigureAwait(false);
                    break;
                case "pull":
                    var restored = await target.RestoreSnapshotAsync(options.GetValueOrDefault("--snapshot") ?? "latest", options.ContainsKey("--snapshot") ? null : tag, Path.GetFullPath(options["--to"]), ct).ConfigureAwait(false);
                    await output.WriteLineAsync($"offsite pull: restored into {restored}".AsMemory(), ct);
                    break;
                default:
                    foreach (var snapshot in await target.ListAsync(ct).ConfigureAwait(false))
                    {
                        await output.WriteLineAsync($"{snapshot.SnapshotId}\t{snapshot.TakenAt.UtcDateTime.ToString("u", CultureInfo.InvariantCulture)}\t{string.Join(',', snapshot.Tags)}".AsMemory(), ct);
                    }

                    break;
            }

            return 0;
        }
        catch (Exception ex) when (ex is InstanceOffsiteException or FormatException or InvalidOperationException or ProcessFailedException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // One safe line: restic's own message (it never echoes the password) is in the exception text for a failed run, nothing else is.
            await output.WriteLineAsync($"offsite {verb} refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }

    private static async Task PushAsync(ResticBackupTarget target, IConfiguration configuration, string from, string tag, TextWriter output, CancellationToken ct)
    {
        var folder = Path.GetFullPath(from);
        if (!Directory.Exists(folder))
            throw new InstanceOffsiteException("--from must name an existing folder.");
        if (tag == _bundleTag && !File.Exists(Path.Combine(folder, "manifest.json")))
            throw new InstanceOffsiteException("--from is not a bundle: it has no manifest.json.");

        var snapshot = await target.PutDirectoryAsync(folder, ["bazaar", tag], ct).ConfigureAwait(false);
        await output.WriteLineAsync($"offsite push: snapshot {snapshot.SnapshotId} ({tag})".AsMemory(), ct);

        // Bundle retention is daily/weekly; WAL retention is keep-last (doc 33, "Offsite WAL retention [PROPOSED]"), and unset keeps everything.
        if (tag == _walTag && Number(configuration["Bazaar:Backup:Offsite:WalKeepLast"]) is { } keepLast)
        {
            await target.ApplyKeepLastAsync(tag, keepLast, ct).ConfigureAwait(false);
            await output.WriteLineAsync($"offsite push: kept the newest {keepLast.ToString(CultureInfo.InvariantCulture)} wal-archive snapshots".AsMemory(), ct);
        }

        if (tag == _bundleTag && Number(configuration["Bazaar:Backup:Offsite:KeepDaily"]) is { } daily && Number(configuration["Bazaar:Backup:Offsite:KeepWeekly"]) is { } weekly)
        {
            await target.ApplyRetentionAsync(tag, daily, weekly, ct).ConfigureAwait(false);
            await output.WriteLineAsync($"offsite push: kept {daily.ToString(CultureInfo.InvariantCulture)} daily and {weekly.ToString(CultureInfo.InvariantCulture)} weekly bundle snapshots".AsMemory(), ct);
        }
    }

    private static async Task<ResticBackupTarget> BuildTargetAsync(IConfiguration configuration, IProcessRunner processes, CancellationToken ct)
    {
        var text = configuration["Bazaar:Backup:Offsite:Target"] ?? "none";
        var kind = text switch
        {
            "restic_s3" => OffsiteTargetKind.ResticS3,
            "restic_b2" => OffsiteTargetKind.ResticB2,
            "none" or "" => OffsiteTargetKind.None,
            _ => throw new InstanceOffsiteException("Bazaar:Backup:Offsite:Target must be none, restic_s3 or restic_b2 for this command."),
        };
        if (kind == OffsiteTargetKind.None)
            throw new InstanceOffsiteException("no offsite target is configured (Bazaar:Backup:Offsite:Target is none); nothing leaves the install by default.");

        var settings = new BackupOffsiteSettings(
            kind,
            configuration["Bazaar:Backup:Offsite:ResticPath"] is { Length: > 0 } restic ? restic : "restic",
            configuration["Bazaar:Backup:Offsite:Repository"] ?? string.Empty,
            configuration["Bazaar:Backup:Offsite:CredentialsRef"] ?? string.Empty);
        var provider = new ResticBackupTargetProvider(kind, processes);
        return (ResticBackupTarget)await provider.CreateAsync(settings, new OffsiteCredentialFiles(), ct).ConfigureAwait(false);
    }

    private static IConfiguration Merge(IConfiguration configuration, IReadOnlyDictionary<string, string> stored)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Fill(string configKey, string settingKey, bool normalise = false)
        {
            if (!string.IsNullOrEmpty(configuration[configKey]) || !stored.TryGetValue(settingKey, out var value) || string.IsNullOrEmpty(value))
            {
                return;
            }

            map[configKey] = normalise ? value.Replace('-', '_') : value;
        }

        Fill("Bazaar:Backup:Offsite:Target", "backup.offsite_target", normalise: true);
        Fill("Bazaar:Backup:Offsite:ResticPath", "backup.offsite_restic_path");
        Fill("Bazaar:Backup:Offsite:Repository", "backup.offsite_repository");
        Fill("Bazaar:Backup:Offsite:CredentialsRef", "backup.offsite_credentials_ref");
        return map.Count == 0 ? configuration : new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(map).Build();
    }

    private static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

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
