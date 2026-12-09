using Bazaar.Server.Rollout.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Rollout.Tests;

public class RolloutComponentTests
{
    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    [Fact]
    public void The_manifest_is_an_optional_feature_with_no_hard_dependency()
    {
        ComponentManifest manifest = RolloutComponent.ManifestDefinition;
        Assert.Equal("rollout", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Contains("rollout-postgres", manifest.SoftDependsOn!);
    }

    [Fact]
    public void The_provider_migration_namespace_matches_its_embedded_sql()
    {
        Assert.Equal("rollout_postgres", RolloutPostgresComponent.ManifestDefinition.Id.Replace('-', '_'));
        string[] names = typeof(PgRolloutStore).Assembly.GetManifestResourceNames();
        Assert.Contains(names, n => n.Contains("rollout_postgres", StringComparison.Ordinal) && n.EndsWith("0001_release_record.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_store_the_driver_and_the_offer_filter_resolve_to_null_and_nothing_moves()
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        new RolloutComponent().AddServices(services, Config());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Null(RolloutComponent.BuildDriver(provider));
        Assert.Null(RolloutComponent.BuildFilter(provider));
    }

    [Fact]
    public void With_a_store_the_driver_and_the_filter_are_built()
    {
        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(Microsoft.Extensions.Logging.Abstractions.NullLogger<>));
        services.AddSingleton<IRolloutStore>(new FakeStore());
        new RolloutComponent().AddServices(services, Config());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.NotNull(RolloutComponent.BuildDriver(provider));
        Assert.NotNull(RolloutComponent.BuildFilter(provider));
        Assert.NotNull(provider.GetService<IRolloutService>());
    }

    [Fact]
    public void A_bad_setting_stops_the_module_at_start()
    {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Rollout:DisabledGates"] = "stable:broad" }).Build();

        Assert.Throws<ArgumentException>(() => new RolloutComponent().AddServices(new ServiceCollection(), config));
    }

    [Fact]
    public void The_release_id_keeps_the_identifier_shape_and_refuses_what_does_not_fit()
    {
        Assert.Equal("stable:0.1.0_a1b2c3d", RolloutIds.ReleaseId("stable", "0.1.0+a1b2c3d"));
        Assert.Null(RolloutIds.ReleaseId("stable", "1 0"));
        Assert.Null(RolloutIds.ReleaseId("stable", new string('1', 200)));
        Assert.Null(RolloutIds.ReleaseId("", "1.0.0"));
    }
}

public class AlertSinkTests
{
    private sealed class FakePublisher : Bazaar.Server.Alerts.IAlertPublisher
    {
        public List<Bazaar.Server.Alerts.AlertPublication> Published { get; } = [];

        public List<string> Resolved { get; } = [];

        public ValueTask<Bazaar.Server.Alerts.AlertPublishResult?> PublishAsync(Bazaar.Server.Alerts.AlertPublication publication, CancellationToken ct = default)
        {
            Published.Add(publication);
            return ValueTask.FromResult<Bazaar.Server.Alerts.AlertPublishResult?>(null);
        }

        public ValueTask ResolveAsync(string fingerprint, string producer, CancellationToken ct = default)
        {
            Resolved.Add(fingerprint);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_halt_is_a_red_identifier_only_alert_and_an_unaccepted_alert_counts_as_not_delivered()
    {
        FakePublisher publisher = new();
        AlertPublisherRolloutSink sink = new(publisher);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sink.SendAsync(new RolloutAlert(RolloutAlertKinds.Halted, "stable:0.2.0", "canary", ["probe_red"], "abc", false), TestContext.Current.CancellationToken));

        Bazaar.Server.Alerts.AlertPublication sent = Assert.Single(publisher.Published);
        Assert.Equal(("red", "rollout.halted:stable:0.2.0", "rollout"), (sent.TierKey, sent.Fingerprint, sent.Producer));
        Assert.Equal("probe_red", sent.PayloadIds["rules"]);
        Assert.Equal("abc", sent.PayloadIds["decision"]);
    }

    [Fact]
    public async Task A_resume_resolves_the_halt_alert()
    {
        FakePublisher publisher = new();

        await new AlertPublisherRolloutSink(publisher).SendAsync(new RolloutAlert(RolloutAlertKinds.Resumed, "stable:0.2.0", "canary", ["fixed"], null, false), TestContext.Current.CancellationToken);

        Assert.Equal(["rollout.halted:stable:0.2.0"], publisher.Resolved);
    }
}
