namespace Bazaar.Server.Rollout;

/// <summary>A module contract failure seen on a cohort. Identifiers only.</summary>
/// <param name="ModuleId">The module id.</param>
/// <param name="Code">The fixed failure code.</param>
/// <param name="Critical">True when the module is critical.</param>
public sealed record RolloutContractFailure(string ModuleId, string Code, bool Critical);

/// <summary>
/// What the collectors know about one cohort over one window (doc 49 section 6 health tie-in, doc 46 section 16.6). Counts and identifiers only.
/// The same shape describes the new build's ring and its baseline.
/// </summary>
/// <param name="Version">The build the cohort runs.</param>
/// <param name="Ring">The ring word of the cohort (canary, early or broad); for a baseline, the ring it stood in.</param>
/// <param name="WindowStart">Start of the observed window.</param>
/// <param name="WindowEnd">End of the observed window.</param>
/// <param name="Devices">Devices that reported in the window.</param>
/// <param name="Sessions">Client sessions in the window.</param>
/// <param name="Crashes">Crashes in the window.</param>
/// <param name="ErrorEvents">Error-code events from the client capture in the window.</param>
/// <param name="StreamAttempts">Stream connection attempts.</param>
/// <param name="StreamFailures">Failed stream attempts.</param>
/// <param name="ContractFailures">Module health contract failures on the version.</param>
/// <param name="SloBurnRate">The server SLO burn rate while the ring is live (1.0 spends the budget exactly on time).</param>
/// <param name="SelfTestsRun">Self-tests the version ran.</param>
/// <param name="SelfTestsFailed">Self-tests that failed.</param>
/// <param name="FailedMigrations">Failed migrations on servers running the version. Any failure counts as a failed self-check.</param>
/// <param name="FailedSignatureChecks">Failed signature checks on the version. Any failure counts as a failed self-check.</param>
/// <param name="RedCriticalProbes">Critical probes red now on servers running the version (the Kodo health status red), as component ids.</param>
public sealed record RolloutCohortReport(
    string Version,
    string Ring,
    DateTimeOffset WindowStart,
    DateTimeOffset WindowEnd,
    int Devices,
    long Sessions,
    long Crashes,
    long ErrorEvents,
    long StreamAttempts,
    long StreamFailures,
    IReadOnlyList<RolloutContractFailure> ContractFailures,
    decimal SloBurnRate,
    int SelfTestsRun,
    int SelfTestsFailed,
    int FailedMigrations,
    int FailedSignatureChecks,
    IReadOnlyList<string> RedCriticalProbes);

/// <summary>
/// Supplies cohort signals to the rollout driver. Providers (Kodo health, client capture, migration and signature records) contribute through
/// this seam; the driver never reads those systems directly. Returning null means "no data": the ring then holds, it never clears (doc 46
/// section 16.6: no halt or clearance by silence). A throw is treated the same way and logged.
/// </summary>
public interface ICohortSignalSource
{
    /// <summary>The cohort of a ring over a window.</summary>
    ValueTask<RolloutCohortReport?> GetCohortAsync(string version, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken);

    /// <summary>
    /// The baseline cohort: the same channel on the previous complete build (<paramref name="baselineVersion"/>) over the same window length
    /// at the same ring. Null when there is no previous build or no data.
    /// </summary>
    ValueTask<RolloutCohortReport?> GetBaselineAsync(string baselineVersion, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken);
}
