using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.StatusIncidents.Subscribers;

/// <summary>
/// Mails the operator's list when an incident update is published (doc 77 section 4.3). The text is the published update itself, so it
/// is public text that passed the linter at publish; it is linted again here because the mail leaves the server, and a block, an
/// unavailable linter or an unavailable sender means no mail (fail closed). A redacted or unpublished update is never mailed. What was
/// delivered is recorded per update and address in the store, so a restart does not mail an update twice. The notifier is
/// <c>system:status-subscribers</c> and writes no incident text; it has no authoring power.
/// </summary>
public sealed class SubscriberNotifier(
    ISubscriberStore subscribers,
    IStatusIncidentStore incidents,
    ISubscriberMailSender sender,
    IAuditLog audit,
    IStatusOptionsProvider options,
    TimeProvider clock,
    IPublicTextLinter? linter = null)
{
    public static readonly Principal NotifierPrincipal = Principal.System("status-subscribers");

    /// <summary>Only incidents published within this window are scanned, so an old backlog is never mailed on first start.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromHours(48);

    /// <summary>Mails every published update that has not been delivered to every subscriber. Returns how many mails were sent.</summary>
    public async Task<int> NotifyAsync(CancellationToken ct)
    {
        if (!options.Current.Enabled || linter is null)
        {
            return 0;
        }

        var list = await subscribers.ListAsync(ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            return 0;
        }

        var now = clock.GetUtcNow();
        var sent = 0;
        foreach (var incident in await incidents.ListIncidentsAsync(ct).ConfigureAwait(false))
        {
            if (incident.State is not (IncidentState.Published or IncidentState.Resolved)
                || incident.PublishedAt is not { } publishedAt || now - publishedAt > Lookback)
            {
                continue;
            }

            var updates = (await incidents.ListUpdatesAsync(incident.Id, ct).ConfigureAwait(false))
                .GroupBy(u => u.Seq)
                .Select(g => g.OrderByDescending(u => u.Revision).First())
                .Where(u => u.State == UpdateState.Published)
                .OrderBy(u => u.Seq);
            foreach (var update in updates)
            {
                var (subject, body) = Compose(incident, update);
                var lint = await linter.LintAsync(subject + "\n" + body, ct).ConfigureAwait(false);
                if (!lint.Passed)
                {
                    continue;
                }

                foreach (var subscriber in list)
                {
                    var key = $"status-update:{incident.Id:N}:{update.Seq}:{update.Revision}:{SubscriberList.AddressHash(subscriber.Address)}";
                    if (await subscribers.HasDeliveredAsync(key, ct).ConfigureAwait(false))
                    {
                        continue;
                    }

                    var outcome = await sender.SendAsync(new SubscriberMessage(key, subscriber.Address, subject, body), ct).ConfigureAwait(false);
                    if (outcome is SubscriberSendOutcome.Sent or SubscriberSendOutcome.AlreadySent)
                    {
                        // Record first: a failing audit append must never lead to a second mail to the same person.
                        await subscribers.RecordDeliveredAsync(key, now, ct).ConfigureAwait(false);
                        await AppendAuditAsync(incident.Id, update, subscriber.Address, now, ct).ConfigureAwait(false);
                        sent += outcome == SubscriberSendOutcome.Sent ? 1 : 0;
                    }
                    else if (outcome is SubscriberSendOutcome.Unavailable or SubscriberSendOutcome.Held)
                    {
                        // The path is closed or waiting for approval: stop this pass and retry at the next tick.
                        return sent;
                    }
                }
            }
        }

        return sent;
    }

    private static (string Subject, string Body) Compose(StatusIncident incident, IncidentUpdate update)
    {
        var subject = "Status update: " + incident.Title;
        var body = $"{incident.Title}\nStatus: {update.Phase}\n\n{update.Message}\n\n"
            + "You receive this because the operator of this service added your address to its status update list. To be removed, ask the operator.";
        return (subject, body);
    }

    private async Task AppendAuditAsync(Guid incidentId, IncidentUpdate update, string address, DateTimeOffset at, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["incident"] = incidentId.ToString("D"),
            ["seq"] = update.Seq.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["address_hash"] = SubscriberList.AddressHash(address),
        };
        await audit.AppendAsync(new AuditEntry(at, NotifierPrincipal.ToString(), SubscriberAuditKinds.Notify, payload.ToJsonString()), ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Drives <see cref="SubscriberNotifier"/> on the status snapshot interval. The notifier is resolved inside the loop, so an unbound store
/// (no store is shipped yet) makes the module idle and never stops the host from starting. A failed pass is retried at the next tick.
/// </summary>
public sealed class SubscriberNotifierService(IServiceProvider services, TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan _idle = TimeSpan.FromSeconds(300);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _idle;
            try
            {
                var notifier = services.GetRequiredService<SubscriberNotifier>();
                _ = await notifier.NotifyAsync(stoppingToken).ConfigureAwait(false);
                wait = TimeSpan.FromSeconds(Math.Max(60, services.GetRequiredService<IStatusOptionsProvider>().Current.SnapshotIntervalSeconds));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or HttpRequestException)
            {
                // Unbound store or mail path down: do nothing now and look again later.
            }

            try
            {
                await Task.Delay(wait, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
