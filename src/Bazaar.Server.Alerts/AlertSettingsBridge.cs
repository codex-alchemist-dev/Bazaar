using Cdax.Settings;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

/// <summary>Pulls the operator's settings into the running module. The reminder sweep calls it at the start of every pass.</summary>
public interface IAlertSettingsRefresher
{
    /// <summary>Reads the settings again. Never throws except on cancellation: a bad or unreadable value keeps the last good one.</summary>
    ValueTask RefreshAsync(CancellationToken ct = default);
}

/// <summary>
/// Bridges the settings store to the parts of the Alert module that hold their own copy (docs/design/96 section 11): the tier set
/// (<c>alerts.tiers</c>), the per-tier policy (<c>alerts.policy.&lt;tier&gt;.*</c>, <c>alerts.tier.yellow.escalate_to_red_hours</c>), the
/// notification recipients (<c>alerts.notify.recipients</c>) and the GC busy rule (<c>alerts.gc.min_lines_between</c>).
/// A tier change that would drop a tier a live alert still holds waits until those alerts are done. Without a settings store the
/// shipped defaults stay.
/// </summary>
public sealed class AlertSettingsBridge(
    ISettingStore store,
    AlertTierRegistry tiers,
    AlertPolicySource policies,
    IAlertStore? alerts = null,
    AlertGcLines? gcLines = null,
    ILogger<AlertSettingsBridge>? logger = null,
    AlertRuntimeSettings? runtime = null) : IAlertSettingsRefresher
{
    public async ValueTask RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            await ApplyTiersAsync(ct).ConfigureAwait(false);
            if (gcLines is not null)
            {
                gcLines.UpdateOptions(new AlertGcOptions(
                    await store.GetAsync(AlertSettings.MinLinesBetween, cancellationToken: ct).ConfigureAwait(false),
                    await store.GetAsync(AlertSettings.DefaultGc, cancellationToken: ct).ConfigureAwait(false)));
            }

            if (runtime is not null)
            {
                await ReadRuntimeAsync(runtime, ct).ConfigureAwait(false);
            }

            var escalateHours = await store.GetAsync(AlertSettings.YellowEscalateToRedHours, cancellationToken: ct).ConfigureAwait(false);
            var built = new Dictionary<string, AlertTierPolicy>(StringComparer.Ordinal);
            foreach (var tier in tiers.Tiers)
            {
                built[tier.Key] = await BuildAsync(tier.Key, escalateHours, ct).ConfigureAwait(false);
            }

            policies.Apply(built, Recipients(await store.GetAsync(AlertSettings.NotifyRecipients, cancellationToken: ct).ConfigureAwait(false)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A stored value that fails its own validator, or a store that is down: keep the last good snapshot.
            if (logger is not null) AlertLog.SettingsRefreshFailed(logger, ex);
        }
    }

    private async ValueTask ReadRuntimeAsync(AlertRuntimeSettings target, CancellationToken ct)
    {
        target.SnoozeMax = TimeSpan.FromHours(await store.GetAsync(AlertSettings.SnoozeMaxHours, cancellationToken: ct).ConfigureAwait(false));
        target.PublishPerMinute = await store.GetAsync(AlertSettings.PublishPerMinute, cancellationToken: ct).ConfigureAwait(false);
        target.RemindersPerHourPerRecipient = await store.GetAsync(AlertSettings.RemindersPerHourPerRecipient, cancellationToken: ct).ConfigureAwait(false);
        target.RedEmergencyInterrupt = await store.GetAsync(AlertSettings.RedEmergencyInterrupt, cancellationToken: ct).ConfigureAwait(false);
        target.RetentionDays = await store.GetAsync(AlertSettings.RetentionDays, cancellationToken: ct).ConfigureAwait(false);
        target.QuietWindow = AlertQuietWindow.TryParse(await store.GetAsync(AlertSettings.QuietWindow, cancellationToken: ct).ConfigureAwait(false), out var window) ? window : null;
    }

    private async ValueTask<AlertTierPolicy> BuildAsync(string tierKey, int escalateHours, CancellationToken ct)
    {
        if (AlertPolicySettings.For(tierKey) is not { } keys)
        {
            return AlertPolicySource.Build(tierKey, tiers, null, null, null, null, escalateHours);
        }

        return AlertPolicySource.Build(
            tierKey,
            tiers,
            await store.GetAsync(keys.ReminderIntervalMin, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(keys.ReminderMax, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(keys.Channels, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(keys.EscalationMin, cancellationToken: ct).ConfigureAwait(false),
            escalateHours);
    }

    private async ValueTask ApplyTiersAsync(CancellationToken ct)
    {
        var keys = await store.GetAsync(AlertSettings.Tiers, cancellationToken: ct).ConfigureAwait(false);
        if (keys.SequenceEqual(tiers.Tiers.Select(t => t.Key), StringComparer.Ordinal))
        {
            return;
        }

        if (alerts is not null)
        {
            var kept = keys.ToHashSet(StringComparer.Ordinal);
            var stranded = (await alerts.ListLiveAsync(AlertReminderSweep.MaxPerPass, ct).ConfigureAwait(false)).Where(a => !kept.Contains(a.TierKey)).ToList();
            if (stranded.Count > 0)
            {
                if (logger is not null) AlertLog.TierChangeWaits(logger, stranded.Count);
                return;
            }
        }

        tiers.Replace(AlertTierRegistry.FromKeys(keys));
    }

    /// <summary>Groups the <c>channel_id=recipient</c> entries by channel id. Entries were checked by the key's validator.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> Recipients(IReadOnlyList<string> entries) =>
        entries
            .Select(e => (At: e.IndexOf('=', StringComparison.Ordinal), Entry: e))
            .Where(p => p.At > 0)
            .GroupBy(p => p.Entry[..p.At], p => p.Entry[(p.At + 1)..], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Distinct(StringComparer.Ordinal)], StringComparer.Ordinal);
}
