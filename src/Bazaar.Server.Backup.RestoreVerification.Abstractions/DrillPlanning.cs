using Cdax.Core;

namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>
/// What a restore drill measured (doc 76 section 10.2). Every value is measured by the drill and stored per drill; none is a fixed number
/// in the design. Throughputs are bytes (or checks) per second and must be positive for an estimate to be computed.
/// </summary>
/// <param name="MeasuredAt">When the drill measured these.</param>
/// <param name="BaseSetBytes">Size of the Postgres base set.</param>
/// <param name="WalBytes">WAL bytes since the base set.</param>
/// <param name="VaultBundleBytes">Size of the Vault bundle.</param>
/// <param name="BlobBytes">Size of the blob objects.</param>
/// <param name="SoulFolderBytes">Size of the Soul folders.</param>
/// <param name="DownlinkBytesPerSecondP50">Measured downlink per target, median.</param>
/// <param name="DownlinkBytesPerSecondP10">Measured downlink per target, slow tenth percentile.</param>
/// <param name="PostgresRestoreBytesPerSecond">Throughput of the Postgres base restore.</param>
/// <param name="WalReplayBytesPerSecond">Throughput of WAL replay.</param>
/// <param name="BlobCount">How many blobs there are to verify.</param>
/// <param name="VerifyChecksPerSecond">Hash and existence checks per second at <paramref name="Concurrency"/>.</param>
/// <param name="Concurrency">The concurrency used for verification.</param>
/// <param name="CpuHeadroom">Free CPU during the drill, 0 to 1.</param>
/// <param name="DiskHeadroom">Free disk throughput during the drill, 0 to 1.</param>
/// <param name="MemoryHeadroom">Free memory during the drill, 0 to 1.</param>
/// <param name="ReachableTargets">How many offsite children were reachable.</param>
/// <param name="TargetsWithNewestSnapshot">How many of them hold the newest snapshot (one-of-N fallback).</param>
public sealed record DrillMeasurements(
    DateTimeOffset MeasuredAt,
    long BaseSetBytes,
    long WalBytes,
    long VaultBundleBytes,
    long BlobBytes,
    long SoulFolderBytes,
    double DownlinkBytesPerSecondP50,
    double DownlinkBytesPerSecondP10,
    double PostgresRestoreBytesPerSecond,
    double WalReplayBytesPerSecond,
    long BlobCount,
    double VerifyChecksPerSecond,
    int Concurrency,
    double CpuHeadroom,
    double DiskHeadroom,
    double MemoryHeadroom,
    int ReachableTargets,
    int TargetsWithNewestSnapshot)
{
    /// <summary>All five transfer sets together.</summary>
    public long TotalBytes => BaseSetBytes + WalBytes + VaultBundleBytes + BlobBytes + SoulFolderBytes;

    /// <summary>The largest single transfer set.</summary>
    public long LargestSetBytes => Math.Max(Math.Max(Math.Max(BaseSetBytes, WalBytes), Math.Max(VaultBundleBytes, BlobBytes)), SoulFolderBytes);
}

/// <summary>The planner's knobs (doc 76 section 10.2). The doc proposes the keys; the values are operator choices with safe defaults.</summary>
/// <param name="RtoTarget"><c>backup.rto_target</c>, default 24 hours (doc 33, PROPOSED).</param>
/// <param name="StalePercent"><c>backup.drill_estimate_stale_pct</c>, default 25: how far the set size may move before the estimate is stale.</param>
/// <param name="SafetyFactor">The factor applied to the summed stages. Not named in doc 76; the default of 1.5 errs on the long side.</param>
public sealed record DrillPlannerOptions(TimeSpan RtoTarget, int StalePercent, double SafetyFactor)
{
    /// <summary>The documented defaults.</summary>
    public static DrillPlannerOptions Default { get; } = new(TimeSpan.FromHours(24), 25, 1.5);
}

/// <summary>The reasons an estimate could not be computed, and the flags on one that was.</summary>
public static class DrillEstimateIssues
{
    /// <summary>A throughput input is zero, negative or not a number.</summary>
    public const string InvalidThroughput = "invalid_throughput";

    /// <summary>A size input is negative.</summary>
    public const string InvalidSize = "invalid_size";

    /// <summary>The set size moved more than the configured percentage since the measurement.</summary>
    public const string SetSizeChanged = "set_size_changed";

    /// <summary>The estimate is longer than the RTO target.</summary>
    public const string ExceedsRto = "exceeds_rto";
}

/// <summary>
/// The restore-time estimate (doc 76 section 10.2): fetch, base restore, WAL replay and verify, in restore order, then a safety factor.
/// <see cref="Computed"/> is false when an input was unusable; the estimate is then unknown, never zero.
/// </summary>
/// <param name="Computed">True when every input was usable.</param>
/// <param name="Conservative">The estimate with the slow (p10) downlink, safety factor included.</param>
/// <param name="Typical">The estimate with the median downlink, safety factor included.</param>
/// <param name="FetchTime">Fetch time at p10, before the safety factor.</param>
/// <param name="BaseRestoreTime">Base restore time, before the safety factor.</param>
/// <param name="WalReplayTime">WAL replay time, before the safety factor.</param>
/// <param name="VerifyTime">Verification time, before the safety factor.</param>
/// <param name="RequiredBytesPerSecond">The largest transfer set divided by the RTO budget: the downlink needed to fetch it alone in time.</param>
/// <param name="InputAge">How old the measurements are.</param>
/// <param name="Stale">True when the set size moved more than the configured percentage since the measurement.</param>
/// <param name="ExceedsRto">True when <see cref="Conservative"/> is longer than the RTO target.</param>
/// <param name="Bottleneck">The longest stage: <c>fetch</c>, <c>base_restore</c>, <c>wal_replay</c> or <c>verify</c>.</param>
/// <param name="Issues">Issue codes from <see cref="DrillEstimateIssues"/>.</param>
public sealed record RestoreEstimate(
    bool Computed,
    TimeSpan Conservative,
    TimeSpan Typical,
    TimeSpan FetchTime,
    TimeSpan BaseRestoreTime,
    TimeSpan WalReplayTime,
    TimeSpan VerifyTime,
    double RequiredBytesPerSecond,
    TimeSpan InputAge,
    bool Stale,
    bool ExceedsRto,
    string? Bottleneck,
    IReadOnlyList<string> Issues);

/// <summary>How a drill ended. A drill with findings is red for the release gate (doc 76 section 10.2, CONVERGENCE row 18).</summary>
public enum DrillOutcome
{
    /// <summary>The verification was clean.</summary>
    Complete,

    /// <summary>The verification had findings or could not be trusted.</summary>
    CompleteWithIssues,
}

/// <summary>A drill record: the verification report and the measurements that feed the next estimate (doc 76 section 10.2).</summary>
/// <param name="DrillId">The drill id.</param>
/// <param name="RecordedBy">Who ran it; <c>service:kodo</c> for a scheduled drill.</param>
/// <param name="Report">The verification report.</param>
/// <param name="Measurements">What the drill measured.</param>
/// <param name="Estimate">The estimate computed from those measurements.</param>
/// <param name="Outcome">The outcome.</param>
public sealed record DrillRecord(
    Guid DrillId, Principal RecordedBy, RestoreVerificationReport Report, DrillMeasurements Measurements, RestoreEstimate Estimate, DrillOutcome Outcome)
{
    /// <summary>True when the release gate is red because the drill had issues.</summary>
    public bool ReleaseGateRed => Outcome == DrillOutcome.CompleteWithIssues;
}
