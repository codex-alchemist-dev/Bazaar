using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Builds the closed <see cref="PublicSnapshot"/> from stored state (doc 77 sections 5 and 7). Only allow-listed fields leave this
/// class: no internal ref, Kodo reference, author or revision. Draft updates are never included; a redacted update shows "[removed]".
/// </summary>
public sealed class SnapshotBuilder(
    IStatusComponentStore components,
    IStatusIncidentStore incidents,
    ComponentAggregator aggregator,
    IStatusOptionsProvider options,
    TimeProvider clock,
    IStatusVersionSource? version = null)
{
    public const string RemovedText = "[removed]";
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(14);

    public async ValueTask<(PublicSnapshot Snapshot, IReadOnlyList<PublicIncident> History)> BuildAsync(CancellationToken ct)
    {
        var opts = options.Current;
        var now = clock.GetUtcNow();
        var evaluated = await aggregator.EvaluateAsync(ct).ConfigureAwait(false);

        var allComponents = (await components.ListComponentsAsync(ct).ConfigureAwait(false)).Where(c => c.Enabled).ToList();
        var samples = await components.ListSamplesAsync(now - TimeSpan.FromDays(opts.UptimeWindowDays), ct).ConfigureAwait(false);
        await components.PruneSamplesAsync(now - TimeSpan.FromDays(opts.UptimeRetentionDays), ct).ConfigureAwait(false);

        var publicIncidents = new List<PublicIncident>();
        foreach (var incident in await incidents.ListIncidentsAsync(ct).ConfigureAwait(false))
        {
            if (incident.State is IncidentState.Draft or IncidentState.Retracted)
            {
                continue;
            }

            var updates = await PublicUpdatesAsync(incident, ct).ConfigureAwait(false);
            if (updates.Count == 0)
            {
                continue;
            }

            var phase = incident.State == IncidentState.Resolved ? IncidentPhase.Resolved : updates.OrderBy(u => u.At).Last().Phase;
            publicIncidents.Add(new PublicIncident(
                incident.Id, incident.Title, phase, incident.Impact, incident.PublishedAt ?? incident.CreatedAt, incident.ResolvedAt, incident.ComponentIds, updates));
        }

        var recent = publicIncidents.Where(i => i.ResolvedAt is null || now - i.ResolvedAt.Value <= RecentWindow).ToList();
        var history = publicIncidents.Where(i => i.ResolvedAt is not null).ToList();

        var windows = (await incidents.ListMaintenanceAsync(ct).ConfigureAwait(false))
            .Where(m => m.State == MaintenanceState.Published && m.EndsAt >= now)
            .Select(m => new PublicMaintenance(m.Id, m.Title, m.StartsAt, m.EndsAt, m.ComponentIds))
            .ToList();

        var snapshot = new PublicSnapshot(
            now,
            now + TimeSpan.FromSeconds(opts.ValidForSeconds),
            opts.PageTitle,
            opts.PageFooter,
            opts.ShowVersion ? version?.Version : null,
            opts.UptimeWindowDays,
            [.. evaluated.Select(e => new PublicComponent(e.Component.Id, e.Component.DisplayName, e.State, e.Reason))],
            recent,
            windows,
            UptimeCalculator.Compute(allComponents, samples, now, opts.UptimeWindowDays));
        return (snapshot, history);
    }

    private async ValueTask<IReadOnlyList<PublicIncidentUpdate>> PublicUpdatesAsync(StatusIncident incident, CancellationToken ct)
    {
        var rows = await incidents.ListUpdatesAsync(incident.Id, ct).ConfigureAwait(false);
        var result = new List<PublicIncidentUpdate>();
        foreach (var seq in rows.Select(r => r.Seq).Distinct().Order())
        {
            // The newest revision of a seq that is published or redacted is what the public sees; draft revisions never leave.
            var shown = rows.Where(r => r.Seq == seq && r.State is UpdateState.Published or UpdateState.Redacted)
                .OrderByDescending(r => r.Revision)
                .FirstOrDefault();
            if (shown is null)
            {
                continue;
            }

            var redacted = shown.State == UpdateState.Redacted;
            result.Add(new PublicIncidentUpdate(shown.Phase, redacted ? RemovedText : shown.Message, shown.CreatedAt, redacted));
        }

        return result;
    }
}
