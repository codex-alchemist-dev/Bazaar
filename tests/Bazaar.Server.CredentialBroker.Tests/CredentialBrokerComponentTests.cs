using Bazaar.Degradation;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.KillSwitch;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Tests;

public sealed class CredentialBrokerComponentTests
{
    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    private static ServiceProvider Build(Dictionary<string, string?> values, Action<IServiceCollection>? more = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        more?.Invoke(services);
        new CredentialBrokerComponent().AddServices(services, configuration);
        return services.BuildServiceProvider();
    }

    private static void AllServices(IServiceCollection s, FakeRevocationStore? revocations)
    {
        var h = new BrokerHarness();
        s.AddSingleton<IAuditLog>(h.Audit);
        s.AddSingleton<ICredentialLeaseStore>(h.Leases);
        s.AddSingleton<ICredentialDirectory>(h.Directory);
        s.AddSingleton<IGitHubAppTokenPort>(h.Tokens);
        s.AddSingleton<IKillSwitchReader>(h.Kill);
        s.AddSingleton<IAgentStateReader>(h.State);
        if (revocations is not null)
        {
            s.AddSingleton<IBrokerRevocationStore>(revocations);
        }
    }

    [Fact]
    public void The_manifest_has_a_description_and_tags()
    {
        var manifest = CredentialBrokerComponent.ManifestDefinition;

        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags!);
    }

    [Fact]
    public async Task With_no_database_the_broker_is_the_unavailable_stand_in_that_refuses_and_health_warns()
    {
        var parts = new Parts();
        await using var sp = Build([], s =>
        {
            s.AddSingleton<IDegradedParts>(parts);
            AllServices(s, revocations: null);
        });

        var broker = Assert.IsType<UnavailableCredentialBroker>(sp.GetRequiredService<ICredentialBroker>());
        var refused = Assert.IsType<LeaseRefused>(await broker.LeaseAsync(BrokerHarness.GitHub()));
        var health = sp.GetServices<IModuleHealth>().Single(m => m.ModuleId == CredentialBrokerModule.ModuleId);
        var ready = await health.ReadinessAsync(CancellationToken.None);

        Assert.Equal(BrokerRefusal.Unavailable, refused.Reason);
        Assert.Contains("credential-broker:revocation-store", parts.Names);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("broker-available", ready.Reason, StringComparison.Ordinal);
        await Assert.ThrowsAsync<PartUnavailableException>(() => broker.RevokeAgentAsync("a", "x"));
    }

    [Fact]
    public async Task With_no_audit_log_the_broker_and_rotation_degrade_and_the_host_still_resolves_them()
    {
        var parts = new Parts();
        await using var sp = Build([], s => s.AddSingleton<IDegradedParts>(parts));

        Assert.IsType<UnavailableCredentialBroker>(sp.GetRequiredService<ICredentialBroker>());
        var rotated = await sp.GetRequiredService<ICredentialRotationService>().RotateAsync("app-key", RotationTrigger.OnDemand);

        Assert.Equal(RotationOutcome.Unavailable, rotated.Outcome);
        Assert.Contains("credential-broker:broker", parts.Names);
        Assert.Contains("credential-broker:rotation", parts.Names);
    }

    [Fact]
    public async Task With_a_store_and_the_services_the_real_broker_resolves_and_health_passes()
    {
        await using var sp = Build([], s => AllServices(s, new FakeRevocationStore()));

        Assert.IsType<CredentialBroker>(sp.GetRequiredService<ICredentialBroker>());
        var health = sp.GetServices<IModuleHealth>().Single(m => m.ModuleId == CredentialBrokerModule.ModuleId);
        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Without_a_grant_source_every_lease_is_refused()
    {
        await using var sp = Build([], s => AllServices(s, new FakeRevocationStore()));

        var refused = Assert.IsType<LeaseRefused>(await sp.GetRequiredService<ICredentialBroker>().LeaseAsync(BrokerHarness.GitHub()));

        Assert.Equal(BrokerRefusal.NoGrant, refused.Reason);
    }

    [Fact]
    public async Task Settings_come_from_the_broker_section_and_are_clamped_to_the_floor()
    {
        await using var sp = Build(new()
        {
            [$"{CredentialBrokerOptions.ConfigurationSection}:DefaultLeaseMinutes"] = "3",
            [$"{CredentialBrokerOptions.ConfigurationSection}:MaxLeaseMinutes"] = "9999",
            [$"{CredentialBrokerOptions.ConfigurationSection}:Rotation:app-key:IntervalHours"] = "48",
        });

        var options = sp.GetRequiredService<CredentialBrokerOptions>();

        Assert.Equal(TimeSpan.FromMinutes(3), options.Limits.DefaultLease);
        Assert.Equal(TimeSpan.FromMinutes(CredentialBrokerOptions.ShippedMaxLeaseMinutesCeiling), options.Limits.MaxLease);
        Assert.Equal(TimeSpan.FromHours(48), options.IntervalFor("app-key"));
    }

    [Fact]
    public async Task With_no_section_the_shipped_defaults_apply()
    {
        await using var sp = Build([]);

        var options = sp.GetRequiredService<CredentialBrokerOptions>();

        Assert.Equal(TimeSpan.FromMinutes(5), options.Limits.DefaultLease);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Limits.MaxLease);
    }
}
