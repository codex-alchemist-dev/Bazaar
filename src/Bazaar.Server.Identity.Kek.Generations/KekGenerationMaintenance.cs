using System.Globalization;
using System.Text.Json.Nodes;

namespace Bazaar.Server.Identity.Kek.Generations;

/// <summary>How a generation job run ended.</summary>
public enum KekGenerationJobStatus
{
    /// <summary>The active KEK provider holds no generations (or none can be read), so there is nothing to do.</summary>
    NotApplicable,

    /// <summary>The provider has no retained generation: nothing was touched and nothing was audited.</summary>
    NoRetainedGenerations,

    /// <summary>A required part is missing (no audit sink, no usable provider): nothing was changed.</summary>
    Unavailable,

    /// <summary>Every retained generation was handled and nothing blocked it.</summary>
    Completed,

    /// <summary>At least one store or consumer blocked a retained generation; see <see cref="KekGenerationJobResult.BlockedStores"/>.</summary>
    Blocked,
}

/// <summary>A store or consumer that stops a retained generation from being re-wrapped or deleted.</summary>
public sealed record KekBlockedStore(string Name, string Reason);

/// <summary>A store that was busy and was left for the next run. A deferral is not a failure: nothing is wrong, but the generations the store may still use are kept.</summary>
public sealed record KekDeferredStore(string Name, string Reason);

/// <summary>What the job did to one retained generation.</summary>
/// <param name="Generation">The generation number.</param>
/// <param name="Rewrapped">Wraps moved to the active generation.</param>
/// <param name="NotMoved">Rows that conflicted or opened under no generation checked (they may name another retained generation).</param>
/// <param name="Deleted">True when the key was destroyed.</param>
/// <param name="Detail">Secret-free text.</param>
public sealed record KekGenerationOutcome(int Generation, int Rewrapped, int NotMoved, bool Deleted, string Detail);

/// <summary>The result of one run of <c>kek.generation_rewrap</c> or <c>kek.generation_cleanup</c>. It names the blocked stores and never carries key material.</summary>
public sealed record KekGenerationJobResult(
    string JobKind,
    KekGenerationJobStatus Status,
    string Detail,
    IReadOnlyList<KekGenerationOutcome> Generations,
    IReadOnlyList<KekBlockedStore> BlockedStores)
{
    /// <summary>The stores that were busy (<see cref="KekRewrapBusyException"/>); they do not make the run <see cref="KekGenerationJobStatus.Blocked"/>, and the next run resumes them.</summary>
    public IReadOnlyList<KekDeferredStore> Deferred { get; init; } = [];

    /// <summary>The result of a run that found nothing to do or could not start.</summary>
    public static KekGenerationJobResult Without(string jobKind, KekGenerationJobStatus status, string detail) => new(jobKind, status, detail, [], []);
}

/// <summary>
/// The re-wrap pass and the cleanup of retired KEK generations (doc 14, "Retired generation cleanup and the re-wrap pass", PROPOSED). Every store is
/// optional: only the stores registered take part. A store or consumer that cannot be re-wrapped or read blocks deletion of the generation and is
/// named in the result; a generation is never deleted on a guess. Both passes are resumable (re-wrap skips rows already under the active generation)
/// and idempotent.
/// </summary>
public sealed class KekGenerationMaintenance(
    IVersionedKekProvider? provider,
    IReadOnlyList<IKekRewrapStore> stores,
    IReadOnlyList<IKekKeyedRewrapStore> keyedStores,
    IKekAuditSink? audit,
    Func<IReadOnlyList<KekBlockedStore>> consumerBlockers,
    TimeProvider time,
    KekGenerationOptions options)
{
    /// <summary>The <c>job.kind</c> of the re-wrap pass.</summary>
    public const string RewrapJobKind = "kek.generation_rewrap";

    /// <summary>The <c>job.kind</c> of the cleanup.</summary>
    public const string CleanupJobKind = "kek.generation_cleanup";

    /// <summary>Audit kind of one cleanup run.</summary>
    public const string CleanupAuditKind = "identity.kek.generation.cleanup";

    // The secret store's scope keys are moved by the scope key rotation (doc 14, "One secret store"), not by this pass; they still count when a deletion is checked.
    private const string _secretScopeStoreType = "Bazaar.Server.Secrets.Postgres.PostgresSecretScopeKeyRewrapStore";

    /// <summary>Moves the wraps of the registered stores off every retained generation.</summary>
    public async Task<KekGenerationJobResult> RewrapAsync(CancellationToken ct) =>
        (await RewrapCoreAsync(RewrapJobKind, ct).ConfigureAwait(false)).Result;

    /// <summary>Runs the re-wrap pass first, then deletes each retained generation that is past retention and that no wrap names.</summary>
    public async Task<KekGenerationJobResult> CleanupAsync(CancellationToken ct)
    {
        var (rewrap, unavailable, deferred) = await RewrapCoreAsync(CleanupJobKind, ct).ConfigureAwait(false);
        if (provider is null || audit is null || rewrap.Status is KekGenerationJobStatus.NotApplicable or KekGenerationJobStatus.NoRetainedGenerations or KekGenerationJobStatus.Unavailable)
        {
            return rewrap;
        }

        var blockers = new List<KekBlockedStore>(unavailable);
        blockers.AddRange(consumerBlockers());
        var retirement = new KekGenerationRetirement(provider, stores, keyedStores, audit, time, options);
        var outcomes = new List<KekGenerationOutcome>();
        foreach (var generation in provider.RetainedGenerations)
        {
            ct.ThrowIfCancellationRequested();
            var moved = rewrap.Generations.FirstOrDefault(g => g.Generation == generation);
            var rewrapped = moved?.Rewrapped ?? 0;
            var notMoved = moved?.NotMoved ?? 0;
            if (blockers.Count == 0 && deferred.Count > 0)
            {
                outcomes.Add(new(generation, rewrapped, notMoved, false, "Not deleted: deferred, " + string.Join(", ", deferred.Select(d => d.Name).Distinct(StringComparer.Ordinal)) + " was busy; the next run resumes."));
                continue;
            }

            if (blockers.Count > 0)
            {
                outcomes.Add(new(generation, rewrapped, notMoved, false, "Not deleted: blocked by " + string.Join(", ", blockers.Select(b => b.Name).Distinct(StringComparer.Ordinal)) + "."));
                continue;
            }

            try
            {
                var result = await retirement.TryDeleteAsync(generation, ct).ConfigureAwait(false);
                outcomes.Add(new(generation, rewrapped, notMoved, result.Deleted, result.Detail));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031 // a store that cannot be read blocks the deletion; it is named, never guessed past
            catch (Exception ex)
#pragma warning restore CA1031
            {
                var blocked = new KekBlockedStore("wrap-check", "the check for wraps naming the generation failed: " + ex.GetType().Name);
                blockers.Add(blocked);
                outcomes.Add(new(generation, rewrapped, notMoved, false, "Not deleted: " + blocked.Reason + "."));
            }
        }

        var status = blockers.Count > 0 ? KekGenerationJobStatus.Blocked : KekGenerationJobStatus.Completed;
        var final = new KekGenerationJobResult(
            CleanupJobKind,
            status,
            outcomes.Any(o => o.Deleted) ? "Deleted retired generations past retention that no wrap names." : "No retained generation was deleted.",
            outcomes,
            blockers)
        {
            Deferred = deferred,
        };
        await AuditAsync(CleanupAuditKind, final, ct).ConfigureAwait(false);
        return final;
    }

    private async Task<(KekGenerationJobResult Result, List<KekBlockedStore> Unavailable, List<KekDeferredStore> Deferred)> RewrapCoreAsync(string jobKind, CancellationToken ct)
    {
        var unavailable = new List<KekBlockedStore>();
        var deferred = new List<KekDeferredStore>();
        if (provider is null)
        {
            return (KekGenerationJobResult.Without(jobKind, KekGenerationJobStatus.NotApplicable, "The active KEK provider holds no generations."), unavailable, deferred);
        }

        var retained = provider.RetainedGenerations;
        if (retained.Count == 0)
        {
            return (KekGenerationJobResult.Without(jobKind, KekGenerationJobStatus.NoRetainedGenerations, "No retained generation."), unavailable, deferred);
        }

        if (audit is null)
        {
            return (KekGenerationJobResult.Without(jobKind, KekGenerationJobStatus.Unavailable, "No KEK audit sink is available; nothing was changed (a re-wrap is never unaudited)."), unavailable, deferred);
        }

        var outcomes = new List<KekGenerationOutcome>();
        foreach (var generation in retained)
        {
            ct.ThrowIfCancellationRequested();
            var from = provider.GetGeneration(generation);
            int rewrapped = 0, notMoved = 0;
            foreach (var store in stores)
            {
                var report = await TryRunAsync(from, [store], [], store.GetType().Name, unavailable, deferred, ct).ConfigureAwait(false);
                if (report is not null)
                {
                    rewrapped += report.Rewrapped;
                    notMoved += report.Conflicts + report.Failed.Count + report.FailedKeys.Count;
                }
            }

            foreach (var store in keyedStores.Where(k => !string.Equals(k.GetType().FullName, _secretScopeStoreType, StringComparison.Ordinal)))
            {
                var report = await TryRunAsync(from, [], [store], store.GetType().Name, unavailable, deferred, ct).ConfigureAwait(false);
                if (report is not null)
                {
                    rewrapped += report.Rewrapped;
                    notMoved += report.Conflicts + report.Failed.Count + report.FailedKeys.Count;
                }
            }

            outcomes.Add(new(generation, rewrapped, notMoved, false, $"Re-wrapped {rewrapped} wrap(s) off generation {generation}."));
        }

        var blocked = unavailable.Concat(consumerBlockers()).DistinctBy(b => b.Name, StringComparer.Ordinal).ToList();
        var result = new KekGenerationJobResult(
            jobKind,
            blocked.Count > 0 ? KekGenerationJobStatus.Blocked : KekGenerationJobStatus.Completed,
            "Re-wrap pass over the registered stores.",
            outcomes,
            blocked)
        {
            Deferred = deferred,
        };
        if (jobKind == RewrapJobKind)
        {
            await AuditAsync("identity.kek.generation.rewrap", result, ct).ConfigureAwait(false);
        }

        return (result, unavailable, deferred);
    }

    private async Task<KekRewrapReport?> TryRunAsync(
        IKekProvider from,
        IReadOnlyList<IKekRewrapStore> guidStores,
        IReadOnlyList<IKekKeyedRewrapStore> textStores,
        string name,
        List<KekBlockedStore> unavailable,
        List<KekDeferredStore> deferred,
        CancellationToken ct)
    {
        try
        {
            return await KekRewriter.RunAsync(from, provider!, guidStores, textStores, audit!, ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (KekRewrapBusyException ex)
        {
            // Busy is a deferral, not a blocker: the rows moved so far stay moved, the next run resumes, and no generation is deleted meanwhile.
            if (!deferred.Any(d => d.Name == name))
            {
                deferred.Add(new KekDeferredStore(name, ex.Message));
            }

            return null;
        }
#pragma warning disable CA1031 // an unavailable store blocks deletion and is named; the other stores still run
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (!unavailable.Any(b => b.Name == name))
            {
                unavailable.Add(new KekBlockedStore(name, "unavailable: " + ex.GetType().Name));
            }

            return null;
        }
    }

    private async Task AuditAsync(string kind, KekGenerationJobResult result, CancellationToken ct)
    {
        var node = new JsonObject
        {
            ["job"] = result.JobKind,
            ["status"] = result.Status.ToString(),
            ["retained"] = new JsonArray([.. result.Generations.Select(g => (JsonNode?)JsonValue.Create(g.Generation))]),
            ["rewrapped"] = result.Generations.Sum(g => g.Rewrapped),
            ["deleted"] = new JsonArray([.. result.Generations.Where(g => g.Deleted).Select(g => (JsonNode?)JsonValue.Create(g.Generation))]),
            ["blocked"] = new JsonArray([.. result.BlockedStores.Select(b => (JsonNode?)JsonValue.Create(b.Name))]),
            ["deferred"] = new JsonArray([.. result.Deferred.Select(d => (JsonNode?)JsonValue.Create(d.Name))]),
            ["at"] = time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture),
        };
        await audit!.RecordAsync(kind, node.ToJsonString(), ct).ConfigureAwait(false);
    }
}
