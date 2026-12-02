namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>
/// Builds the restore verification report (doc 76 section 10.1). It is read only: it lists the restored objects and the database's
/// references, hashes what is stored now (in parallel, up to the configured concurrency) and sorts every finding into its own list. The
/// order of the restore steps is checked first: a verification that did not follow objects then database is never clean, because it would
/// report false orphans. A source that cannot be read is never an empty source: the report is not clean and says so.
/// </summary>
public sealed class RestoreVerifier(IRestoredObjectStore objects, IRestoredReferenceSource references, TimeProvider clock)
{
    /// <summary>The reason code when a source could not be read.</summary>
    public const string SourceUnavailable = "source_unavailable";

    /// <summary>Verifies a restore that ran <paramref name="stepsRun"/>, hashing with at most <paramref name="concurrency"/> reads at once.</summary>
    public async ValueTask<RestoreVerificationReport> VerifyAsync(IReadOnlyList<RestoreStep> stepsRun, int concurrency, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stepsRun);
        ArgumentOutOfRangeException.ThrowIfLessThan(concurrency, 1);
        var now = clock.GetUtcNow();
        if (RestoreOrder.Violation(stepsRun) is { } violation)
        {
            return Empty(stepsRun, now, violation);
        }

        try
        {
            var stored = new List<StoredObject>();
            await foreach (var item in objects.ListAsync(ct).ConfigureAwait(false))
            {
                stored.Add(item);
            }

            var refs = new List<ObjectReference>();
            await foreach (var reference in references.ListAsync(ct).ConfigureAwait(false))
            {
                refs.Add(reference);
            }

            return await BuildAsync(stepsRun, stored, refs, concurrency, now, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Empty(stepsRun, now, SourceUnavailable);
        }
    }

    private async ValueTask<RestoreVerificationReport> BuildAsync(
        IReadOnlyList<RestoreStep> stepsRun, List<StoredObject> stored, List<ObjectReference> refs, int concurrency, DateTimeOffset now, CancellationToken ct)
    {
        var orphanedIds = refs.Where(r => string.IsNullOrEmpty(r.Address)).Select(r => r.LogicalId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var referenced = refs.Where(r => !string.IsNullOrEmpty(r.Address)).Select(r => r.Address!).ToHashSet(StringComparer.Ordinal);
        var present = stored.Select(s => s.Address).ToHashSet(StringComparer.Ordinal);

        var unreferenced = stored.Where(s => !referenced.Contains(s.Address)).Select(s => s.Location).Order(StringComparer.Ordinal).ToList();
        var missing = referenced.Where(a => !present.Contains(a)).ToList();

        var mismatches = new List<HashMismatch>();
        using var gate = new SemaphoreSlim(concurrency);
        var checks = stored.Select(async item =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return (Item: item, Hash: await objects.HashStoredAsync(item, ct).ConfigureAwait(false));
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        foreach (var (item, hash) in await Task.WhenAll(checks).ConfigureAwait(false))
        {
            if (hash is null)
            {
                missing.Add(item.Address);
            }
            else if (!string.Equals(hash, item.Address, StringComparison.OrdinalIgnoreCase))
            {
                mismatches.Add(new HashMismatch(item.Address, hash));
            }
        }

        return new RestoreVerificationReport(
            stepsRun,
            orphanedIds,
            [.. missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            unreferenced,
            [.. mismatches.OrderBy(m => m.Address, StringComparer.Ordinal)],
            stored.Count,
            refs.Count,
            now);
    }

    private static RestoreVerificationReport Empty(IReadOnlyList<RestoreStep> stepsRun, DateTimeOffset now, string reason) =>
        new(stepsRun, [], [], [], [], 0, 0, now, reason);
}
