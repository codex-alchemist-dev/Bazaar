namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>
/// The restore-drill planner (doc 76 section 10.2, PROPOSED formula): estimated restore time is fetch plus base restore plus WAL replay plus
/// verify, in restore order, times a safety factor. Stages are summed with no overlap, which errs long; the doc allows overlap only for
/// independent streams and gives no basis to model it. The inputs are measured by the drill, never fixed here. An unusable input gives an
/// estimate that is not computed, never a zero or an infinity.
/// </summary>
public static class RestoreDrillPlanner
{
    /// <summary>
    /// Plans from <paramref name="measurements"/>. <paramref name="currentSetBytes"/> is today's total backup set size (from the backup status);
    /// when it moved more than <see cref="DrillPlannerOptions.StalePercent"/> from the measured total, the estimate is marked stale.
    /// </summary>
    public static RestoreEstimate Plan(DrillMeasurements measurements, DrillPlannerOptions options, long currentSetBytes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(options);
        var age = now - measurements.MeasuredAt;
        var issues = new List<string>();

        if (new[] { measurements.BaseSetBytes, measurements.WalBytes, measurements.VaultBundleBytes, measurements.BlobBytes, measurements.SoulFolderBytes, measurements.BlobCount }.Any(v => v < 0)
            || currentSetBytes < 0)
        {
            issues.Add(DrillEstimateIssues.InvalidSize);
        }

        if (new[]
            {
                measurements.DownlinkBytesPerSecondP10, measurements.DownlinkBytesPerSecondP50,
                measurements.PostgresRestoreBytesPerSecond, measurements.WalReplayBytesPerSecond, measurements.VerifyChecksPerSecond,
            }.Any(v => !double.IsFinite(v) || v <= 0)
            || options.SafetyFactor < 1 || !double.IsFinite(options.SafetyFactor) || options.RtoTarget <= TimeSpan.Zero)
        {
            issues.Add(DrillEstimateIssues.InvalidThroughput);
        }

        if (issues.Count > 0)
        {
            return new RestoreEstimate(false, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0, age, false, false, null, issues);
        }

        var fetch = Seconds(measurements.TotalBytes / measurements.DownlinkBytesPerSecondP10);
        var fetchTypical = Seconds(measurements.TotalBytes / measurements.DownlinkBytesPerSecondP50);
        var baseRestore = Seconds(measurements.BaseSetBytes / measurements.PostgresRestoreBytesPerSecond);
        var replay = Seconds(measurements.WalBytes / measurements.WalReplayBytesPerSecond);
        var verify = Seconds(measurements.BlobCount / measurements.VerifyChecksPerSecond);

        var conservative = (fetch + baseRestore + replay + verify) * options.SafetyFactor;
        var typical = (fetchTypical + baseRestore + replay + verify) * options.SafetyFactor;
        var required = measurements.LargestSetBytes / options.RtoTarget.TotalSeconds;

        var stale = measurements.TotalBytes == 0
            ? currentSetBytes > 0
            : Math.Abs(currentSetBytes - measurements.TotalBytes) * 100.0 / measurements.TotalBytes > options.StalePercent;
        if (stale)
        {
            issues.Add(DrillEstimateIssues.SetSizeChanged);
        }

        var exceeds = conservative > options.RtoTarget;
        if (exceeds)
        {
            issues.Add(DrillEstimateIssues.ExceedsRto);
        }

        return new RestoreEstimate(
            true, conservative, typical, fetch, baseRestore, replay, verify, required, age, stale, exceeds, Bottleneck(fetch, baseRestore, replay, verify), issues);
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds / 4));

    private static string Bottleneck(TimeSpan fetch, TimeSpan baseRestore, TimeSpan replay, TimeSpan verify)
    {
        var longest = new[] { ("fetch", fetch), ("base_restore", baseRestore), ("wal_replay", replay), ("verify", verify) }.MaxBy(s => s.Item2);
        return longest.Item1;
    }
}
