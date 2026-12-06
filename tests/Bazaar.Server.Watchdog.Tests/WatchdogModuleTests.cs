using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>Manifest, composition and audit wiring (doc 75 sections 4, 5.12 and 5.13).</summary>
public sealed class WatchdogModuleTests
{
    [Fact]
    public void The_manifest_is_the_one_in_doc_75_section_4()
    {
        var m = WatchdogComponent.ManifestDefinition;

        Assert.Equal("watchdog", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["kodo"], m.Soft);
        Assert.True(m.EnabledByDefault); // owner, 2026-12-06: on by default
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
        Assert.Equal("watchdog", m.MigrationNamespace);
    }

    [Fact]
    public void The_migration_is_embedded_under_the_watchdog_namespace_and_creates_the_four_tables()
    {
        var names = typeof(WatchdogComponent).Assembly.GetManifestResourceNames();
        var sql = Assert.Single(names, n => n.EndsWith("watchdog.0001_watchdog.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(typeof(WatchdogComponent).Assembly.GetManifestResourceStream(sql)!);
        var text = reader.ReadToEnd();

        foreach (var table in new[] { "watchdog_service", "watchdog_event", "watchdog_version_seen", "watchdog_boot" })
        {
            Assert.Contains(table, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Composition_resolves_the_services_and_a_registered_audit_log_receives_events_with_principal_actors()
    {
        var audit = new CapturingAudit();
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(audit);
        services.AddSingleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        new WatchdogComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IWatchdogRegistry>().Register(new WatchedServiceDescriptor("turn-runner", "agents"));
        provider.GetRequiredService<IWatchdogRegistry>().Retire("turn-runner", "gone", Principal.User("dom"), "test");
        provider.GetRequiredService<IWatchdogClient>().Kick("turn-runner", "i1", "0.1.0");
        await provider.GetRequiredService<WatchdogDetector>().TickAsync(CancellationToken.None);

        Assert.Contains(audit.Entries, e => e.Kind == "watchdog.service.registered" && e.Actor == "service:agents");
        Assert.DoesNotContain(audit.Entries, e => e.Kind == "watchdog.service.retired"); // never kicked, nothing to retire
        Assert.All(audit.Entries, e => Assert.True(Principal.TryParse(e.Actor, out _), e.Actor));
        Assert.Contains(provider.GetServices<ISettingContribution>(), c => c is WatchdogSettingContribution);
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is WatchdogDetectorLoop);
        Assert.IsType<DenyAllKickTokenValidator>(provider.GetRequiredService<IKickTokenValidator>());
    }

    [Fact]
    public async Task A_retired_instance_is_audited_under_the_callers_principal()
    {
        var f = new WatchdogFixture();
        var audit = new CapturingAudit();
        var detector = new WatchdogDetector(f.Registry, [new AuditWatchdogEventSink(audit)], f.Clock, f.Options);
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");

        f.Registry.Retire("turn-runner", "i1", Principal.User("dom"), "decommissioned");
        await detector.TickAsync(CancellationToken.None);

        var entry = Assert.Single(audit.Entries, e => e.Kind == "watchdog.service.retired");
        Assert.Equal("user:dom", entry.Actor);
        Assert.Contains("\"service\":\"turn-runner\"", entry.Payload, StringComparison.Ordinal);
        Assert.Contains("\"instance\":\"i1\"", entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Silence_is_audited_as_watchdog_service_silent_by_the_watchdog_principal()
    {
        var f = new WatchdogFixture();
        var audit = new CapturingAudit();
        var detector = new WatchdogDetector(f.Registry, [new AuditWatchdogEventSink(audit)], f.Clock, f.Options);
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        f.Advance(120);

        await detector.TickAsync(CancellationToken.None);

        var entry = Assert.Single(audit.Entries, e => e.Kind == "watchdog.service.silent");
        Assert.Equal("service:watchdog", entry.Actor);
        Assert.Contains("silent_for_s", entry.Payload, StringComparison.Ordinal);
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            Entries.Add(e);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The module health contract (doc 75 section 5.13, doc 46 section 10.3).</summary>
public sealed class WatchdogHealthContractTests
{
    private static WatchdogModuleHealth CreateContract()
    {
        var f = new WatchdogFixture();
        return new WatchdogModuleHealth(f.Registry, f.Detector);
    }

    // The checks of Cdax.Kodo.Testing's ModuleHealthContractTests base, run directly: that project pins a newer xunit than this repo.
    [Fact]
    public async Task The_contract_passes_the_kodo_contract_checks()
    {
        var violations = await ModuleHealthContractCheck.VerifyAsync("watchdog", () => CreateContract(), TestContext.Current.CancellationToken);

        Assert.True(violations.Count == 0, string.Join("; ", violations));
    }

    [Fact]
    public async Task The_self_test_does_not_pass_in_zero_time()
    {
        var result = await CreateContract().SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);

        Assert.False(result.Status == HealthStatus.Pass && result.Duration == TimeSpan.Zero);
    }

    [Fact]
    public async Task Liveness_fails_when_the_detector_has_stalled_and_passes_after_a_pass()
    {
        var f = new WatchdogFixture();
        var health = new WatchdogModuleHealth(f.Registry, f.Detector);
        await f.TickAsync();
        f.Advance(3 * f.Options.CheckIntervalSeconds);
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(CancellationToken.None)).Status);

        f.Advance(1);
        Assert.Equal(HealthStatus.Fail, (await health.LivenessAsync(CancellationToken.None)).Status);

        await f.TickAsync();
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Readiness_warns_before_the_first_pass_and_while_a_critical_service_is_silent()
    {
        var f = new WatchdogFixture();
        var health = new WatchdogModuleHealth(f.Registry, f.Detector);
        f.Register(critical: true);
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        Assert.Equal(HealthStatus.Warn, (await health.ReadinessAsync(CancellationToken.None)).Status);

        await f.TickAsync();
        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);

        f.Advance(120);
        Assert.Equal(HealthStatus.Warn, (await health.ReadinessAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_silent_service_that_is_not_critical_does_not_warn_the_watchdog_itself()
    {
        var f = new WatchdogFixture();
        var health = new WatchdogModuleHealth(f.Registry, f.Detector);
        f.Register();
        f.Registry.Kick("turn-runner", "i1", "0.1.0");
        await f.TickAsync();
        f.Advance(120);

        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task The_self_test_really_runs_and_leaves_the_live_registry_untouched()
    {
        var f = new WatchdogFixture();
        var health = new WatchdogModuleHealth(f.Registry, f.Detector);

        var result = await health.SelfTestAsync(SelfTestScope.Full, CancellationToken.None);

        Assert.Equal(HealthStatus.Pass, result.Status);
        Assert.True(result.Duration > TimeSpan.Zero);
        Assert.True(result.LeftNoResidue);
        Assert.Empty(f.Detector.Check().States);
    }

    [Fact]
    public void The_only_declared_dependency_is_soft_kodo()
    {
        var f = new WatchdogFixture();

        var dependency = Assert.Single(new WatchdogModuleHealth(f.Registry, f.Detector).Dependencies);

        Assert.Equal(("kodo", DependencyKind.Soft), (dependency.Id, dependency.Kind));
    }
}
