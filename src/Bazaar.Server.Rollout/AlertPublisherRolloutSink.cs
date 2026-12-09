using Bazaar.Server.Alerts;

namespace Bazaar.Server.Rollout;

/// <summary>
/// Delivers rollout alerts through the Alerts module (doc 96). A halt is a red alert with the identifiers only (release id, ring, rule ids,
/// decision digest, and whether the manual-rollback offer applies), deduplicated by release id. A resume resolves it. When the Alerts module
/// is absent the publisher answers null, which is reported as a failed delivery so the driver retries instead of calling the halt told.
/// </summary>
internal sealed class AlertPublisherRolloutSink(IAlertPublisher publisher) : IRolloutAlertSink
{
    internal const string Producer = "rollout";

    internal static string Fingerprint(string releaseId) => "rollout.halted:" + releaseId;

    public async ValueTask SendAsync(RolloutAlert alert, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alert);
        if (alert.Kind == RolloutAlertKinds.Resumed)
        {
            await publisher.ResolveAsync(Fingerprint(alert.ReleaseId), Producer, cancellationToken).ConfigureAwait(false);
            return;
        }

        Dictionary<string, string> ids = new(StringComparer.Ordinal)
        {
            ["release"] = alert.ReleaseId,
            ["ring"] = alert.Ring,
            ["rules"] = string.Join(',', alert.Reasons),
            ["manual_rollback_offered"] = alert.ManualRollbackOffered ? "true" : "false",
        };
        if (alert.DecisionDigest is { } digest)
        {
            ids["decision"] = digest;
        }

        AlertPublishResult? result = await publisher.PublishAsync(
            new AlertPublication(Producer, alert.Kind, Fingerprint(alert.ReleaseId), "red", alert.ReleaseId, ids), cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            throw new InvalidOperationException("The alert was not accepted.");
        }
    }
}
