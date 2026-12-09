using System.Collections.Concurrent;
using Cdax.Jobs;

namespace Bazaar.Server.Identity.Kek.Generations;

/// <summary>The last result of each generation job, kept in memory for the module's health and for the operator. Never carries key material.</summary>
public sealed class KekGenerationJobLog
{
    private readonly ConcurrentDictionary<string, KekGenerationJobResult> _last = new(StringComparer.Ordinal);

    /// <summary>The last result of <paramref name="jobKind"/>, or null when it has not run since the host started.</summary>
    public KekGenerationJobResult? Last(string jobKind) => _last.GetValueOrDefault(jobKind);

    internal void Record(KekGenerationJobResult result) => _last[result.JobKind] = result;
}

/// <summary>The <c>kek.generation_rewrap</c> job. A missing part is a result (<see cref="KekGenerationJobStatus.Unavailable"/>), not a thrown failure, so the poller does not retry it in a loop.</summary>
public sealed class KekGenerationRewrapJobHandler(Func<KekGenerationMaintenance?> maintenance, KekGenerationJobLog log) : IJobHandler
{
    /// <inheritdoc />
    public string Kind => KekGenerationMaintenance.RewrapJobKind;

    /// <inheritdoc />
    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var run = maintenance();
        log.Record(run is null
            ? KekGenerationJobResult.Without(Kind, KekGenerationJobStatus.Unavailable, "The KEK generation jobs are not wired in this install.")
            : await run.RewrapAsync(ct).ConfigureAwait(false));
    }
}

/// <summary>The <c>kek.generation_cleanup</c> job. It runs the re-wrap pass first, so the order of the two scheduled jobs does not matter.</summary>
public sealed class KekGenerationCleanupJobHandler(Func<KekGenerationMaintenance?> maintenance, KekGenerationJobLog log) : IJobHandler
{
    /// <inheritdoc />
    public string Kind => KekGenerationMaintenance.CleanupJobKind;

    /// <inheritdoc />
    public async Task HandleAsync(JobRecord job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var run = maintenance();
        log.Record(run is null
            ? KekGenerationJobResult.Without(Kind, KekGenerationJobStatus.Unavailable, "The KEK generation jobs are not wired in this install.")
            : await run.CleanupAsync(ct).ConfigureAwait(false));
    }
}
