using System.Text.Json.Nodes;
using Bazaar.Host.Subcommands;
using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Constellation.MemoryGraph;

/// <summary>
/// <c>Bazaar.Server.Host memory-graph doc-ids [--run --confirm]</c> (docs/design/constellation-memory-graph.md, "Convergence design", item 5):
/// the operator trigger of <see cref="MemoryGraphDocIdMigrator"/>. The migrator never runs on startup. Without flags it is a dry run that
/// prints the report and changes nothing. <c>--run</c> needs <c>--confirm</c> as well; the run then maps doc ids, prints what it did and
/// appends one <c>memory.graph.doc_ids.migrated</c> audit entry (counts and note ids only). Reads the same host configuration as the service
/// and refuses on a database whose schema is not current. Returns 0 on success and 1 when refused or failed. There is no admin panel
/// surface for maintenance yet. Contributed through <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// </summary>
public sealed class MemoryGraphSubcommand : ICdaxModule, IHostSubcommand
{
    /// <summary>The audit kind of a confirmed run.</summary>
    public const string RunAuditKind = "memory.graph.doc_ids.migrated";

    /// <summary>The audit actor: the operator at the host command line.</summary>
    public const string Actor = "operator:cli";

    /// <summary>The most note ids written to one audit entry; a larger run records the count only beyond this.</summary>
    public const int MaxAuditedNoteIds = 500;

    private const string _usage = "usage: memory-graph doc-ids [--run --confirm]";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "constellation-memory-graph-command",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        Provides: ["host:subcommand:memory-graph"],
        Description: "Operator command memory-graph doc-ids: maps memory graph notes to document ids, dry run first.",
        Tags: ["constellation", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "memory-graph";

    /// <inheritdoc />
    public string Summary => "memory-graph doc-ids [--run --confirm]: map memory graph notes to document ids (dry run without flags).";

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }

    /// <inheritdoc />
    public Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return RunAsync(args, context.Output, context.Configuration, context.Database, ct);
    }

    /// <summary>Runs the command. Exposed for tests, which pass their own database opener.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, IConfiguration configuration, IHostSubcommandDatabase database, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(database);

        if (args.Length == 0 || !args[0].Equals("doc-ids", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        var flags = args[1..].Select(a => a.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        bool run = flags.Remove("--run");
        bool confirm = flags.Remove("--confirm");
        if (flags.Count > 0 || (confirm && !run))
        {
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        if (run && !confirm)
        {
            await output.WriteLineAsync("memory-graph doc-ids --run refused: add --confirm to change data; run without flags for a dry run first.".AsMemory(), ct);
            return 1;
        }

        NpgsqlDataSource dataSource;
        try
        {
            dataSource = (NpgsqlDataSource)await database.OpenCurrentAsync(ct);
        }
        catch (HostSubcommandRefusedException ex)
        {
            await output.WriteLineAsync($"memory-graph refused: {ex.Message}".AsMemory(), ct);
            return 1;
        }

        Guid? vaultId = Guid.TryParse(configuration[ConstellationComponent.VaultIdKey], out var parsed) ? parsed : null;
        var migrator = new MemoryGraphDocIdMigrator(dataSource, vaultId);

        if (!run)
        {
            await WriteReportAsync(await migrator.DryRunAsync(ct), output, ct);
            return 0;
        }

        var report = await migrator.RunAsync(ct);
        await WriteReportAsync(report, output, ct);
        await AuditAsync(new PostgresAuditLog(dataSource), report, ct);
        await output.WriteLineAsync($"Audited as {RunAuditKind}.".AsMemory(), ct);
        return 0;
    }

    /// <summary>Appends the audit entry of a confirmed run: counts and mapped note ids, never paths or titles.</summary>
    internal static Task AuditAsync(IAuditLog log, MemoryDocIdReport report, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["mapped"] = report.Mappings.Count,
            ["rows_updated"] = report.RowsUpdated,
            ["unmapped"] = report.Unmapped.Count,
            ["conflicts"] = report.Conflicts.Count,
            ["already_mapped"] = report.AlreadyMapped,
            ["note_ids"] = new JsonArray([.. report.Mappings.Take(MaxAuditedNoteIds).Select(m => (JsonNode?)JsonValue.Create(m.NoteId))]),
            ["note_ids_truncated"] = report.Mappings.Count > MaxAuditedNoteIds,
        };
        AuditPayloadGuard.Ensure(payload);
        return log.AppendAsync(new AuditEntry(DateTimeOffset.UtcNow, Actor, RunAuditKind, payload.ToJsonString()), ct);
    }

    /// <summary>One summary line, then one line per note: mapped notes with their doc id, unmapped and conflicting notes with the reason.</summary>
    private static async Task WriteReportAsync(MemoryDocIdReport report, TextWriter output, CancellationToken ct)
    {
        await output.WriteLineAsync(
            $"{(report.DryRun ? "dry run" : "run")}: {report.Mappings.Count} to map, {report.Unmapped.Count} unmapped, " +
            $"{report.Conflicts.Count} conflicts, {report.AlreadyMapped} already mapped, {report.RowsUpdated} rows updated.",
            ct);
        foreach (var mapping in report.Mappings)
        {
            await output.WriteLineAsync($"  map {mapping.NoteId} -> {mapping.DocId:D} ({mapping.Rows} rows)", ct);
        }

        foreach (var issue in report.Unmapped)
        {
            await output.WriteLineAsync($"  unmapped {issue.NoteId}: {issue.Reason}", ct);
        }

        foreach (var issue in report.Conflicts)
        {
            await output.WriteLineAsync($"  conflict {issue.NoteId}: {issue.Reason}", ct);
        }
    }
}
