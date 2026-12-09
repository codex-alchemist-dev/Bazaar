using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.ColumnSeal.Backfill;

/// <summary>
/// <c>bazaar-server storage seal-backfill --table &lt;name&gt; [--plan] [--batch N] [--confirm-backup] [--maintenance]</c> and
/// <c>storage seal-backfill verify [--table &lt;name&gt;]</c> (doc 63 section 9, "Sealing what is already written", PROPOSED). Owner-started and
/// audited. A run seals the rows of one table that were written before their column was sealed, in batches, resumable by key (a row with
/// plain text and no ciphertext is the cursor). It is refused unless the operator states that the host is stopped or in maintenance
/// (<c>--maintenance</c>) and that a backup restore point exists (<c>--confirm-backup</c>); <c>--plan</c> and <c>verify</c> only read.
/// The append-only tables on <see cref="AppendOnlyBackfillAllowlist"/> are sealed with their row trigger lifted inside each batch's
/// transaction. <c>--wipe-plain-pages</c> is the owner's last step (doc 63 section 9, step 6): <c>VACUUM FULL</c> of one sealed table so the old plain
/// pages leave the heap, refused unless the table has no plain row left. Output and audit entries carry table and column names and counts, never row content. Returns 0 on success, 1 when refused or
/// failed.
/// </summary>
public static class SealBackfillCommand
{
    /// <summary>The audit actor: the operator at the host command line.</summary>
    public const string Actor = "operator:cli";

    /// <summary>One entry per committed batch: table, column, rows.</summary>
    public const string BatchAuditKind = "seal.backfill.batch";

    /// <summary>Written before the first batch of an append-only table: the table and its trigger names.</summary>
    public const string TriggerLiftedAuditKind = "seal.backfill.trigger_lifted";

    /// <summary>Written after the last batch (or after a failed run): whether every trigger copy was found enabled.</summary>
    public const string TriggerRestoredAuditKind = "seal.backfill.trigger_restored";

    /// <summary>Written after <c>VACUUM FULL</c> of a sealed table: the table and counts only.</summary>
    public const string WipePlainPagesAuditKind = "seal.backfill.wipe_plain_pages";

    /// <summary>The default rows per batch (doc 63 section 9).</summary>
    public const int DefaultBatchSize = 500;

    /// <summary>The number of sealed rows <c>verify</c> opens per column.</summary>
    public const int VerifySampleSize = 100;

    private const string _usage =
        "usage: storage seal-backfill --table <name> [--plan] [--batch N] [--confirm-backup] [--maintenance] | storage seal-backfill --table <name> --wipe-plain-pages --maintenance --confirm-backup | storage seal-backfill verify [--table <name>]";

    /// <summary>Runs the command with the arguments after <c>seal-backfill</c>.</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, SealBackfillServices services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(services);

        var verify = args.Length > 0 && args[0].Equals("verify", StringComparison.OrdinalIgnoreCase);
        var parsed = Parse(verify ? args[1..] : args);
        if (parsed.Error is not null || (verify && (parsed.Plan || parsed.Wipe || parsed.Batch is not null || parsed.ConfirmBackup || parsed.Maintenance)))
        {
            await output.WriteLineAsync($"storage seal-backfill: {parsed.Error ?? "verify takes only --table"}".AsMemory(), ct);
            await output.WriteLineAsync(_usage.AsMemory(), ct);
            return 1;
        }

        if (parsed.Table is not null && services.Registry.Find(parsed.Table) is null)
        {
            await output.WriteLineAsync($"storage seal-backfill refused: '{parsed.Table}' has no seal backfill. Tables: {string.Join(", ", services.Registry.Names)}.".AsMemory(), ct);
            return 1;
        }

        try
        {
            if (verify)
                return await VerifyAsync(parsed.Table, output, services, ct);
            if (parsed.Plan)
                return await PlanAsync(parsed.Table, output, services, ct);
            if (parsed.Table is null)
            {
                await output.WriteLineAsync("storage seal-backfill: --table is required (or --plan to count every table).".AsMemory(), ct);
                await output.WriteLineAsync(_usage.AsMemory(), ct);
                return 1;
            }

            if (!parsed.Maintenance || !parsed.ConfirmBackup)
            {
                await output.WriteLineAsync(
                    "storage seal-backfill refused: a run needs --maintenance (the host is stopped or in maintenance, so no append races a batch) and --confirm-backup (a restore point exists, doc 33). Run with --plan first.".AsMemory(), ct);
                return 1;
            }

            if (parsed.Wipe)
                return await WipePlainPagesAsync(parsed.Table, output, services, ct);

            return await RunTableAsync(parsed.Table, parsed.Batch ?? DefaultBatchSize, output, services, ct);
        }
        catch (ColumnBackfillRefusedException e)
        {
            await output.WriteLineAsync($"storage seal-backfill refused: {e.Message}".AsMemory(), ct);
            return 1;
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or ColumnSealException or InvalidOperationException or ArgumentException or FormatException)
        {
            // The exception type only: its text can carry a connection string or a value.
            await output.WriteLineAsync($"storage seal-backfill failed ({e.GetType().Name}); nothing of the failed batch was kept.".AsMemory(), ct);
            return 1;
        }
    }

    private static async Task<int> PlanAsync(string? table, TextWriter output, SealBackfillServices services, CancellationToken ct)
    {
        foreach (var name in table is null ? services.Registry.Names : [table])
        {
            if (table is null && !await ColumnBackfill.TableExistsAsync(services.Privileged, name, ct))
            {
                await output.WriteLineAsync($"plan: {name}: table not present (component not installed), skipped".AsMemory(), ct);
                continue;
            }

            var mode = AppendOnlyBackfillAllowlist.Find(name) is { } ao ? $"append-only, trigger {string.Join(", ", ao.Triggers)} lifted per batch" : "plain update";
            foreach (var spec in services.Registry.Find(name)!)
            {
                var rows = await ColumnBackfill.CountRemainingAsync(services.Privileged, spec, ct);
                await output.WriteLineAsync($"plan: {name}.{spec.PlainColumn}: {rows} rows to seal ({mode})".AsMemory(), ct);
            }
        }

        await output.WriteLineAsync("plan: nothing was changed".AsMemory(), ct);
        return 0;
    }

    private static async Task<int> RunTableAsync(string table, int batch, TextWriter output, SealBackfillServices services, CancellationToken ct)
    {
        var appendOnly = AppendOnlyBackfillAllowlist.Find(table);
        var observer = new AuditObserver(services.Audit, output);
        if (appendOnly is not null)
            await AuditAsync(services.Audit, TriggerLiftedAuditKind, new JsonObject { ["table"] = table, ["triggers"] = ToArray(appendOnly.Triggers) }, ct);

        long total = 0;
        try
        {
            foreach (var spec in services.Registry.Find(table)!)
            {
                var rows = appendOnly is null
                    ? await ColumnBackfill.RunAsync(services.Privileged, services.Sealer, spec, batch, observer, ct)
                    : await ColumnBackfill.RunAppendOnlyAsync(services.Privileged, services.Sealer, spec, appendOnly, batch, observer, ct);
                total += rows;
                await output.WriteLineAsync($"sealed {table}.{spec.PlainColumn}: {rows} rows".AsMemory(), ct);
            }
        }
        finally
        {
            if (appendOnly is not null)
            {
                // The DDL is transactional, so a failed batch has already re-enabled the trigger; this reads it back from a fresh connection.
                var enabled = await ColumnBackfill.TriggersEnabledAsync(services.Privileged, appendOnly, CancellationToken.None);
                await AuditAsync(services.Audit, TriggerRestoredAuditKind, new JsonObject { ["table"] = table, ["triggers"] = ToArray(appendOnly.Triggers), ["enabled"] = enabled }, CancellationToken.None);
                await output.WriteLineAsync($"trigger check: {(enabled ? "enabled" : "NOT ENABLED")} ({string.Join(", ", appendOnly.Triggers)})".AsMemory(), CancellationToken.None);
            }
        }

        await output.WriteLineAsync($"done: {total} rows sealed in {table}. Next: storage seal-backfill verify --table {table}".AsMemory(), ct);
        return 0;
    }

    /// <summary>
    /// Doc 63 section 9 step 6. It seals nothing: it checks that no plain row of the table is left (the same counts <c>verify</c> reports) and
    /// then runs <c>VACUUM FULL</c> on the table, outside a transaction. The table name is one of the registry's (code, never free input) and is
    /// quoted. On a partitioned table the parent's statement rewrites every partition. The pre-seal dump is not touched here: the command does not
    /// know where the operator staged it, so it prints the reminder to remove it through the doc 61 secure-removal step.
    /// </summary>
    private static async Task<int> WipePlainPagesAsync(string table, TextWriter output, SealBackfillServices services, CancellationToken ct)
    {
        var specs = services.Registry.Find(table)!;
        long remaining = 0;
        var clean = true;
        foreach (var spec in specs)
        {
            var report = await ColumnBackfill.VerifyAsync(services.Privileged, services.Sealer, spec, VerifySampleSize, ct);
            remaining += report.PlainRemaining;
            clean &= report.Clean;
        }

        if (!clean)
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"storage seal-backfill refused: {table} still has {remaining} plain rows or fails verify; run the backfill and verify first. Nothing was changed.").AsMemory(), ct);
            return 1;
        }

        await using (var command = services.Privileged.CreateCommand("VACUUM FULL " + QuoteIdentifier(table)))
        {
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(ct);
        }

        await AuditAsync(services.Audit, WipePlainPagesAuditKind, new JsonObject { ["table"] = table, ["columns"] = specs.Count, ["plainRemaining"] = remaining }, ct);
        await output.WriteLineAsync($"wiped plain pages: VACUUM FULL {table} done, the old plain pages left the heap.".AsMemory(), ct);
        await output.WriteLineAsync(
            "reminder: the dump staged before the backfill (doc 63 section 9, step 1) still holds the plain rows. Remove it through the doc 61 secure-removal step; this command does not delete files. VACUUM FULL does not zero the freed blocks or the WAL: run it on the encrypted volume.".AsMemory(), ct);
        return 0;
    }

    private static string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task<int> VerifyAsync(string? table, TextWriter output, SealBackfillServices services, CancellationToken ct)
    {
        var clean = true;
        foreach (var name in table is null ? services.Registry.Names : [table])
        {
            if (table is null && !await ColumnBackfill.TableExistsAsync(services.Privileged, name, ct))
            {
                await output.WriteLineAsync($"verify {name}: table not present (component not installed), skipped".AsMemory(), ct);
                continue;
            }

            foreach (var spec in services.Registry.Find(name)!)
            {
                var report = await ColumnBackfill.VerifyAsync(services.Privileged, services.Sealer, spec, VerifySampleSize, ct);
                clean &= report.Clean;
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                    $"verify {name}.{spec.PlainColumn}: plain remaining {report.PlainRemaining}, both forms {report.Both}, neither {report.Neither}, sampled {report.Sampled}, failed to open {report.SampleFailures}").AsMemory(), ct);
            }
        }

        // Every allowlisted trigger, whichever table was asked for: a lifted trigger is the one thing that must never stay.
        foreach (var allowed in AppendOnlyBackfillAllowlist.All)
        {
            if (table is null && !await ColumnBackfill.TableExistsAsync(services.Privileged, allowed.Table, ct))
                continue;
            var enabled = await ColumnBackfill.TriggersEnabledAsync(services.Privileged, allowed, ct);
            clean &= enabled;
            await output.WriteLineAsync($"verify trigger {allowed.Table} ({string.Join(", ", allowed.Triggers)}): {(enabled ? "enabled" : "NOT ENABLED")}".AsMemory(), ct);
        }

        await output.WriteLineAsync((clean ? "verify: clean" : "verify: NOT clean").AsMemory(), ct);
        return clean ? 0 : 1;
    }

    private static JsonArray ToArray(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);

    private static Task AuditAsync(IAuditLog log, string kind, JsonObject payload, CancellationToken ct)
    {
        AuditPayloadGuard.Ensure(payload);
        return log.AppendAsync(new AuditEntry(DateTimeOffset.UtcNow, Actor, kind, payload.ToJsonString()), ct);
    }

    private sealed class AuditObserver(IAuditLog log, TextWriter output) : IColumnBackfillObserver
    {
        public async ValueTask BatchSealedAsync(string table, string column, long rows, CancellationToken cancellationToken)
        {
            await AuditAsync(log, BatchAuditKind, new JsonObject { ["table"] = table, ["column"] = column, ["rows"] = rows }, cancellationToken);
            await output.WriteLineAsync($"batch {table}.{column}: {rows} rows".AsMemory(), cancellationToken);
        }
    }

    private static Parsed Parse(string[] args)
    {
        var p = new Parsed();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--table" when i + 1 < args.Length:
                    p.Table = args[++i];
                    break;
                case "--batch" when i + 1 < args.Length:
                    if (!int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
                        return p with { Error = "--batch must be a whole number of at least 1" };
                    p.Batch = n;
                    break;
                case "--plan":
                    p.Plan = true;
                    break;
                case "--confirm-backup":
                    p.ConfirmBackup = true;
                    break;
                case "--wipe-plain-pages":
                    p.Wipe = true;
                    break;
                case "--maintenance":
                    p.Maintenance = true;
                    break;
                default:
                    return p with { Error = $"unknown or incomplete option '{args[i]}'" };
            }
        }

        return p;
    }

    private sealed record Parsed
    {
        public string? Table { get; set; }

        public int? Batch { get; set; }

        public bool Plan { get; set; }

        public bool Wipe { get; set; }

        public bool ConfirmBackup { get; set; }

        public bool Maintenance { get; set; }

        public string? Error { get; init; }
    }
}
