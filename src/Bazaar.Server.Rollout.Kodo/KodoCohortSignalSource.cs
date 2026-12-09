using Bazaar.Server.Kodo;

namespace Bazaar.Server.Rollout.Kodo;

/// <summary>
/// Cohort signals from Kodo's own health (doc 46 section 16.6, doc 49 section 6). It sees one server, this one: when the requested build is the
/// running build and this install is in the requested ring, it reports one device and the critical probes that are red now. It cannot see
/// client sessions, crashes, stream attempts or the SLO burn rate (client capture, doc 41, is not built), so it reports none of them and a
/// ring fed only by this source still cannot clear as healthy. It can halt a ring: a red probe is a real signal. Anything else answers
/// null (no data), and the ring holds.
/// </summary>
public sealed class KodoCohortSignalSource(IKodoStatusSource status, IRingMembership membership, RolloutKodoOptions options) : ICohortSignalSource
{
    /// <inheritdoc />
    public ValueTask<RolloutCohortReport?> GetCohortAsync(string version, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken)
    {
        if (options.InstallId is null || options.Version is null
            || !string.Equals(options.Version, version, StringComparison.Ordinal)
            || status.Latest is not { } snapshot)
        {
            return ValueTask.FromResult<RolloutCohortReport?>(null);
        }

        // The ring is per release; this adapter only knows the version, so the ring rule runs on the id the driver gives releases.
        if (RolloutIds.ReleaseId(channel, version) is not { } releaseId
            || !string.Equals(membership.RingFor(releaseId, options.InstallId), ring, StringComparison.Ordinal))
        {
            return ValueTask.FromResult<RolloutCohortReport?>(null);
        }

        string[] red = [.. snapshot.Components.Where(c => string.Equals(c.State, "red", StringComparison.Ordinal)).Select(c => c.Id).Order(StringComparer.Ordinal)];
        return ValueTask.FromResult<RolloutCohortReport?>(new RolloutCohortReport(
            version, ring, windowStart, windowEnd,
            Devices: 1, Sessions: 0, Crashes: 0, ErrorEvents: 0, StreamAttempts: 0, StreamFailures: 0,
            ContractFailures: [], SloBurnRate: 0m, SelfTestsRun: 0, SelfTestsFailed: 0, FailedMigrations: 0, FailedSignatureChecks: 0,
            RedCriticalProbes: red));
    }

    /// <inheritdoc />
    public ValueTask<RolloutCohortReport?> GetBaselineAsync(string baselineVersion, string channel, string ring, DateTimeOffset windowStart, DateTimeOffset windowEnd, CancellationToken cancellationToken) =>
        ValueTask.FromResult<RolloutCohortReport?>(null);
}
