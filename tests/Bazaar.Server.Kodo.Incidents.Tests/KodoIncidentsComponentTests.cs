using Bazaar.Server.Kodo.Incidents.Postgres;
using Cdax.Core;
using Cdax.Kodo.Incidents;
using Cdax.Kodo.Responder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo.Incidents.Tests;

public class KodoIncidentsComponentTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void The_manifest_is_an_optional_feature_with_no_hard_dependency()
    {
        ComponentManifest manifest = KodoIncidentsComponent.ManifestDefinition;
        Assert.Equal("kodo-incidents", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
    }

    [Fact]
    public void The_provider_migration_namespace_matches_its_embedded_sql()
    {
        Assert.Equal("kodo_incidents_postgres", KodoIncidentsPostgresComponent.ManifestDefinition.Id.Replace('-', '_'));
        string[] names = typeof(PgIncidentStore).Assembly.GetManifestResourceNames();
        Assert.Contains(names, n => n.Contains("kodo_incidents_postgres", StringComparison.Ordinal) && n.EndsWith("0001_incident.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void The_options_default_to_the_conservative_values_and_read_the_section()
    {
        Assert.Equal(new IncidentOptions().CriticalRedGrace, KodoIncidentsComponent.ReadOptions(null).CriticalRedGrace);
        IConfiguration config = Config(
            ("Bazaar:Kodo:Incidents:CriticalRedGraceSeconds", "120"),
            ("Bazaar:Kodo:Incidents:EnterRequiresStepUp", "true"),
            ("Bazaar:Kodo:Incidents:ConfigAllowlist", "a.b, c.d"));

        IncidentOptions options = KodoIncidentsComponent.ReadOptions(config.GetSection(KodoIncidentsComponent.SectionName));

        Assert.Equal(TimeSpan.FromSeconds(120), options.CriticalRedGrace);
        Assert.True(options.EnterRequiresStepUp);
        Assert.Equal(["a.b", "c.d"], options.ConfigAllowlist.Order());
    }

    [Fact]
    public void A_grace_looser_than_the_floor_is_refused_at_start()
    {
        IConfiguration config = Config(("Bazaar:Kodo:Incidents:CriticalRedGraceSeconds", "3600"));
        Assert.Throws<ArgumentOutOfRangeException>(() => KodoIncidentsComponent.ReadOptions(config.GetSection(KodoIncidentsComponent.SectionName)));
    }

    [Fact]
    public void Without_a_store_the_controller_resolves_to_null_so_the_exit_answers_no_incident_support()
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        new KodoIncidentsComponent().AddServices(services, Config());
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IncidentController>());
        Assert.Contains(KodoIncidentsComponent.ManifestDefinition.SoftDependsOn!, d => d == "kodo-incidents-postgres");
    }

    [Fact]
    public void A_gate_registered_as_null_degrades_the_controller_instead_of_throwing()
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddSingleton<IIncidentStore, NullStore>();
        services.AddSingleton<IIncidentJournal, NullJournal>();
        services.AddSingleton<IApprovalGate>(_ => null!);
        new KodoIncidentsComponent().AddServices(services, Config());
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IncidentController>());
    }

    [Fact]
    public void With_a_store_and_a_gate_the_controller_is_built_over_the_registered_listeners()
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddSingleton<IIncidentStore, NullStore>();
        services.AddSingleton<IIncidentJournal, NullJournal>();
        services.AddSingleton<IApprovalGate, NullGate>();
        new KodoIncidentsComponent().AddServices(services, Config());
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<IncidentController>());
        Assert.IsType<FanOutFreezeSink>(provider.GetRequiredService<IIncidentFreezeSink>());
    }

    private sealed class NullStore : IIncidentStore
    {
        public ValueTask<long> NextNumberAsync(CancellationToken cancellationToken) => ValueTask.FromResult(1L);
        public ValueTask<IncidentRecord?> LoadAsync(string incidentId, CancellationToken cancellationToken) => ValueTask.FromResult<IncidentRecord?>(null);
        public ValueTask SaveAsync(IncidentRecord record, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<IReadOnlyList<IncidentRecord>> ListUnsettledAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<IncidentRecord>>([]);
    }

    private sealed class NullJournal : IIncidentJournal
    {
        public ValueTask AppendAsync(IncidentJournalEntry entry, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class NullGate : IApprovalGate
    {
        public ValueTask<ApprovalResult> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ApprovalResult(ApprovalDecision.TimedOut, "x", request.RequestDigest, false));
    }
}
