using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>The audit kinds of restore verification (doc 76 section 10.2).</summary>
public static class RestoreVerificationAuditKinds
{
    /// <summary>A random integrity sample ran.</summary>
    public const string Sampled = "backup.verify.sampled";

    /// <summary>A verification or sample found a problem (one entry per finding list that has entries).</summary>
    public const string Finding = "backup.verify.finding";

    /// <summary>A restore drill finished; carries the report hash.</summary>
    public const string DrillCompleted = "backup.drill.completed";
}

/// <summary>The operator's choices (doc 76 section 10.2, PROPOSED keys of doc 33). Values are the documented defaults.</summary>
/// <param name="SamplePercent"><c>backup.verify_sample_pct</c>, default 5.</param>
/// <param name="Concurrency"><c>backup.verify_concurrency</c>, default 8.</param>
/// <param name="Planner">The planner's knobs: <c>backup.rto_target</c>, <c>backup.drill_estimate_stale_pct</c> and the safety factor.</param>
public sealed record RestoreVerificationOptions(int SamplePercent, int Concurrency, DrillPlannerOptions Planner)
{
    /// <summary>The documented defaults.</summary>
    public static RestoreVerificationOptions Default { get; } = new(5, 8, DrillPlannerOptions.Default);
}

/// <summary>
/// Runs the three jobs of doc 76 section 10: verify a restore, sample the stored objects, and close a drill with its report and estimate.
/// Every run is audited with the acting <see cref="Principal"/> (<c>service:kodo</c> for a scheduled run). The service reads and audits only:
/// it holds no restore dependency, so a finding can never start one. An audit failure stops the run (nothing happens unrecorded).
/// </summary>
public sealed class RestoreVerificationService(
    RestoreVerifier verifier, IntegritySampler sampler, IAuditLog audit, RestoreVerificationOptions options, TimeProvider clock)
{
    /// <summary>The principal of a scheduled run.</summary>
    public static Principal Scheduled { get; } = Principal.Service("kodo");

    /// <summary>Verifies a restore that ran <paramref name="stepsRun"/> and audits any findings.</summary>
    public async ValueTask<RestoreVerificationReport> VerifyAsync(IReadOnlyList<RestoreStep> stepsRun, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var report = await verifier.VerifyAsync(stepsRun, options.Concurrency, ct).ConfigureAwait(false);
        await AuditFindingsAsync(by, "verify", report, ct).ConfigureAwait(false);
        return report;
    }

    /// <summary>Hashes a random sample, audits it, and audits any finding. A finding notifies; it never starts a restore.</summary>
    public async ValueTask<IntegritySampleReport> SampleAsync(Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        var sample = await sampler.SampleAsync(options.SamplePercent, options.Concurrency, ct).ConfigureAwait(false);
        await AppendAsync(by, RestoreVerificationAuditKinds.Sampled, w =>
        {
            w.WriteNumber("listed", sample.Listed);
            w.WriteNumber("sampled", sample.Sampled);
            w.WriteNumber("findings", sample.FindingCount);
            w.WriteString("action", sample.Action.ToString());
        }, ct).ConfigureAwait(false);
        if (sample.FindingCount > 0)
        {
            await AppendAsync(by, RestoreVerificationAuditKinds.Finding, w =>
            {
                w.WriteString("source", "sample");
                w.WriteNumber("missing_objects", sample.MissingObjects.Count);
                w.WriteNumber("hash_mismatches", sample.HashMismatches.Count);
            }, ct).ConfigureAwait(false);
        }

        return sample;
    }

    /// <summary>
    /// Closes a drill: verifies the restore, plans the estimate from the measurements, builds the record and audits its completion with the
    /// report hash. A drill whose report is not clean is <see cref="DrillOutcome.CompleteWithIssues"/> and red for the release gate.
    /// </summary>
    public async ValueTask<DrillRecord> CompleteDrillAsync(
        IReadOnlyList<RestoreStep> stepsRun, DrillMeasurements measurements, long currentSetBytes, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(by);
        var report = await VerifyAsync(stepsRun, by, ct).ConfigureAwait(false);
        var estimate = RestoreDrillPlanner.Plan(measurements, options.Planner, currentSetBytes, clock.GetUtcNow());
        var record = new DrillRecord(
            Guid.NewGuid(), by, report, measurements, estimate, report.Clean ? DrillOutcome.Complete : DrillOutcome.CompleteWithIssues);
        await AppendAsync(by, RestoreVerificationAuditKinds.DrillCompleted, w =>
        {
            w.WriteString("drill_id", record.DrillId);
            w.WriteString("report_sha256", ReportHash(report));
            w.WriteString("outcome", record.Outcome.ToString());
            w.WriteBoolean("estimate_computed", estimate.Computed);
            w.WriteBoolean("exceeds_rto", estimate.ExceedsRto);
        }, ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>The SHA-256 of the report's findings, as lower-case hex. Equal reports hash alike; the time of the run is not part of it.</summary>
    public static string ReportHash(RestoreVerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("reason", report.NotCleanReason);
            WriteList(w, "steps", report.StepsRun.Select(s => s.ToString()));
            WriteList(w, "orphaned_logical_ids", report.OrphanedLogicalIds);
            WriteList(w, "missing_objects", report.MissingObjects);
            WriteList(w, "unreferenced_objects", report.UnreferencedObjects);
            WriteList(w, "hash_mismatches", report.HashMismatches.Select(m => m.Address + ":" + m.ActualHash));
            w.WriteNumber("objects_checked", report.ObjectsChecked);
            w.WriteNumber("references_checked", report.ReferencesChecked);
            w.WriteEndObject();
        }

        return Convert.ToHexStringLower(SHA256.HashData(stream.ToArray()));
    }

    private static void WriteList(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
        {
            w.WriteStringValue(value);
        }

        w.WriteEndArray();
    }

    private Task AuditFindingsAsync(Principal by, string source, RestoreVerificationReport report, CancellationToken ct) =>
        report.Clean
            ? Task.CompletedTask
            : AppendAsync(by, RestoreVerificationAuditKinds.Finding, w =>
            {
                w.WriteString("source", source);
                w.WriteString("not_clean_reason", report.NotCleanReason);
                w.WriteNumber("orphaned_logical_ids", report.OrphanedLogicalIds.Count);
                w.WriteNumber("missing_objects", report.MissingObjects.Count);
                w.WriteNumber("unreferenced_objects", report.UnreferencedObjects.Count);
                w.WriteNumber("hash_mismatches", report.HashMismatches.Count);
            }, ct);

    private Task AppendAsync(Principal actor, string kind, Action<Utf8JsonWriter> payload, CancellationToken ct)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            payload(writer);
            writer.WriteEndObject();
        }

        return audit.AppendAsync(new AuditEntry(clock.GetUtcNow(), actor.ToString(), kind, Encoding.UTF8.GetString(stream.ToArray())), ct);
    }
}
