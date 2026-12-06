using Bazaar.Server.Alerts;
using Cdax.Core;
using Cdax.Kodo.Incidents;
using Cdax.Kodo.Responder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Kodo.Incidents.Tests;

/// <summary>Doc 46 16.9: incident notifications use the one shared AlertRouter, so they reach the Alert module and share dedupe with Kodo's other alerts.</summary>
public sealed class KodoIncidentNotificationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Recording : IAlertPublisher
    {
        public List<AlertPublication> Published { get; } = [];

        public ValueTask<AlertPublishResult?> PublishAsync(AlertPublication publication, CancellationToken ct = default)
        {
            lock (Published)
            {
                Published.Add(publication);
            }

            return ValueTask.FromResult<AlertPublishResult?>(null);
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default) => ValueTask.CompletedTask;
    }

    private sealed class MemoryStore : IIncidentStore
    {
        private readonly Dictionary<string, IncidentRecord> _records = [];

        public ValueTask<long> NextNumberAsync(CancellationToken cancellationToken) => ValueTask.FromResult(1L);

        public ValueTask<IncidentRecord?> LoadAsync(string incidentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(_records.GetValueOrDefault(incidentId));

        public ValueTask SaveAsync(IncidentRecord record, CancellationToken cancellationToken)
        {
            _records[record.Id] = record;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<IncidentRecord>> ListUnsettledAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<IncidentRecord>>([.. _records.Values]);
    }

    private sealed class MemoryJournal : IIncidentJournal
    {
        public ValueTask AppendAsync(IncidentJournalEntry entry, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class Gate : IApprovalGate
    {
        public ValueTask<ApprovalResult> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ApprovalResult(ApprovalDecision.Approved, "a", request.RequestDigest, false));
    }

    private static ServiceProvider Compose(Recording alerts)
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<IAlertPublisher>(alerts);
        services.AddSingleton<IIncidentStore, MemoryStore>();
        services.AddSingleton<IIncidentJournal, MemoryJournal>();
        services.AddSingleton<IApprovalGate, Gate>();
        services.AddBazaarKodo();
        new KodoIncidentsComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    private static IncidentOpenRequest AutoOpen() =>
        new(IncidentTrigger.IntegrityFailure, "kodo.self.signature_verify", "Integrity failure", AlertSeverity.Critical,
            Principal.User("ignored"), "auto_trigger", ["kodo"], [], new HashSet<string>(StringComparer.Ordinal));

    [Fact]
    public async Task Opening_an_incident_reaches_the_alert_module_through_the_shared_router()
    {
        Recording alerts = new();
        await using ServiceProvider sp = Compose(alerts);

        IncidentResult opened = await sp.GetRequiredService<IncidentController>().OpenAsync(AutoOpen(), Ct);

        Assert.True(opened.Ok, opened.Code);
        AlertPublication published = Assert.Single(alerts.Published);
        Assert.Equal(KodoAlertChannel.Producer, published.Producer);
        Assert.Equal("kodo.incident", published.Kind);
        Assert.Equal("red", published.TierKey);
        Assert.Equal($"kodo.incident:{opened.Incident!.Id}", published.Fingerprint);
    }

    [Fact]
    public async Task The_notifier_and_the_alert_service_share_one_router_so_dedupe_is_shared()
    {
        Recording alerts = new();
        await using ServiceProvider sp = Compose(alerts);
        IncidentRecord incident = (await sp.GetRequiredService<IncidentController>().OpenAsync(AutoOpen(), Ct)).Incident!;
        Assert.Single(alerts.Published);

        // The same incident alert raised through the monitor's service path is a duplicate of the one the controller sent.
        KodoAlert same = sp.GetRequiredService<IncidentNotifier>().Build(incident, IncidentNotice.Opened);
        AlertRouteResult? viaService = await sp.GetRequiredService<KodoAlertService>().RaiseAsync(same, Ct);

        Assert.NotNull(viaService);
        Assert.Equal(AlertDecision.Suppressed, viaService.Decision);
        Assert.Equal("duplicate", viaService.Reason);

        AlertRouteResult viaNotifier = await sp.GetRequiredService<IncidentNotifier>().NotifyAsync(incident, IncidentNotice.Opened, Ct);
        Assert.Equal("duplicate", viaNotifier.Reason);
        Assert.Single(alerts.Published);
    }

    [Fact]
    public void There_is_one_router_instance()
    {
        using ServiceProvider sp = Compose(new Recording());
        Assert.Same(sp.GetRequiredService<AlertRouter>(), sp.GetRequiredService<AlertRouter>());
        Assert.Same(sp.GetRequiredService<IncidentNotifier>(), sp.GetRequiredService<IncidentNotifier>());
    }
}
