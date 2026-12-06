using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Watchdog;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.SleepWake.Tests;

/// <summary>Manifest, composition, settings and audit (doc 75 sections 4, 5.11 and 5.12).</summary>
public sealed class SleepWakeModuleTests
{
    private static readonly SettingActor _operator = new(Principal.User("setup-plan"), SettingRole.Operator);
    private static readonly SettingRegistry _known = new(new SleepWakeSettingContribution().Settings);

    private static SettingEvaluation Eval(string name, string json)
    {
        Assert.True(_known.TryGet(name, out var definition));
        using var doc = JsonDocument.Parse(json);
        return definition!.Evaluate(_operator, doc.RootElement);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => "Bazaar:SleepWake:" + v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void The_manifest_is_the_one_in_doc_75_section_4()
    {
        var m = SleepWakeComponent.ManifestDefinition;

        Assert.Equal("sleep-wake", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["watchdog", "kodo", "degradation"], m.Soft);
        Assert.False(m.EnabledByDefault);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
        Assert.Equal("sleep_wake", m.MigrationNamespace);
    }

    [Fact]
    public void The_migration_is_embedded_under_the_sleep_wake_namespace_and_creates_the_three_tables()
    {
        var assembly = typeof(SleepWakeComponent).Assembly;
        var resource = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("sleep_wake.0001_sleep_wake.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        var text = reader.ReadToEnd();

        foreach (var table in new[] { "sleep_policy", "sleep_schedule", "sleep_transition" })
        {
            Assert.Contains(table, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_abstractions_carry_no_third_party_dependency()
    {
        var referenced = typeof(ISleepCoordinator).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.All(referenced, name => Assert.True(
            name.StartsWith("System", StringComparison.Ordinal) || name is "netstandard" or "Cdax.Core" or "Bazaar.Server.Providers.Abstractions" or "mscorlib",
            name));
    }

    [Fact]
    public void The_defaults_are_the_safe_ones_from_the_doc()
    {
        Assert.False(SleepWakeSettings.Enabled.Default);
        Assert.Equal(30, SleepWakeSettings.DrainTimeoutSeconds.Default);
        Assert.Equal(30, SleepWakeSettings.WakeTimeoutSeconds.Default);
        Assert.Equal(2, SleepWakeSettings.WakeRetryMax.Default);
        Assert.Equal(12, SleepWakeSettings.MaxWakesPerHour.Default);
        Assert.Equal(30, SleepWakeSettings.ScheduleTickSeconds.Default);
        Assert.Equal(TimeSpan.FromMinutes(30), SleepWakeSettingNames.DefaultIdleTimeout);
        var options = SleepWakeOptions.FromConfiguration(Config());
        Assert.False(options.Enabled);
        Assert.Equal((30, 30, 2, 12, 30), (options.DrainTimeoutSeconds, options.WakeTimeoutSeconds, options.WakeRetryMax, options.MaxWakesPerHour, options.ScheduleTickSeconds));
    }

    [Fact]
    public void Loosening_the_wake_limit_needs_the_owner_but_tightening_does_not()
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval("sleepwake.max_wakes_per_hour", "6").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval("sleepwake.max_wakes_per_hour", "12").Outcome);
        var loosened = Eval("sleepwake.max_wakes_per_hour", "24");
        Assert.Equal(SettingWriteOutcome.PendingApproval, loosened.Outcome);
        Assert.Equal(ApprovalTier.Tier2, loosened.ApprovalTier);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("sleepwake.max_wakes_per_hour", "0").Outcome);
    }

    [Theory]
    [InlineData("sleepwake.enabled", "true", true)]
    [InlineData("sleepwake.enabled", "\"yes\"", false)]
    [InlineData("sleepwake.wake_retry_max", "0", true)]
    [InlineData("sleepwake.wake_retry_max", "11", false)]
    [InlineData("sleepwake.drain_timeout_seconds", "0", false)]
    [InlineData("sleepwake.wake_timeout_seconds", "3600", true)]
    [InlineData("sleepwake.schedule_tick_seconds", "3601", false)]
    public void Each_key_enforces_its_bounds_and_type(string key, string json, bool accepted)
    {
        Assert.Equal(accepted ? SettingWriteOutcome.Accepted : SettingWriteOutcome.Rejected, Eval(key, json).Outcome);
    }

    [Fact]
    public void Configuration_reads_per_service_policy_and_rejects_nonsense_at_start()
    {
        var options = SleepWakeOptions.FromConfiguration(Config(("Enabled", "true"), ("Policy:llama", "idle_timeout"), ("IdleTimeoutMinutes:llama", "10")));
        Assert.True(options.Enabled);
        Assert.Equal(SleepPolicy.IdleTimeout, options.Policies["llama"]);
        Assert.Equal(10, options.IdleTimeoutMinutes["llama"]);

        Assert.Throws<InvalidOperationException>(() => SleepWakeOptions.FromConfiguration(Config(("Policy:llama", "always"))));
        Assert.Throws<InvalidOperationException>(() => SleepWakeOptions.FromConfiguration(Config(("WakeTimeoutSeconds", "0"))));
        Assert.Throws<InvalidOperationException>(() => SleepWakeOptions.FromConfiguration(Config(("IdleTimeoutMinutes:llama", "0"))));
        Assert.Throws<InvalidOperationException>(() => SleepWakeOptions.FromConfiguration(Config(("Enabled", "maybe"))));
    }

    [Fact]
    public async Task Composition_resolves_everything_and_registers_the_watchdog_descriptor_when_the_watchdog_is_installed()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
        new WatchdogComponent().AddServices(services, new ConfigurationBuilder().Build());
        new SleepWakeComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<ISleepCoordinator>(), provider.GetRequiredService<ISleepRegistry>());
        Assert.NotNull(provider.GetRequiredService<ISleepPolicyAdmin>());
        Assert.NotNull(provider.GetRequiredService<IActivityReporter>());
        Assert.Contains(provider.GetServices<ISettingContribution>(), c => c is SleepWakeSettingContribution);
        Assert.Contains(provider.GetServices<IHostedService>(), h => h is SleepWakeLoop);
        Assert.Contains(provider.GetRequiredService<IWatchdogReader>().Check().States, s => s.ServiceId == SleepWakeLoop.ServiceId);
    }

    [Fact]
    public async Task Composition_without_the_watchdog_still_works_the_soft_edge_only_degrades()
    {
        var services = new ServiceCollection();
        new SleepWakeComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<SleepCoordinator>());
        Assert.Null(provider.GetService<IWatchdogRegistry>());
    }

    [Fact]
    public async Task With_no_database_the_stores_refuse_writes_read_empty_and_report_the_missing_database()
    {
        var services = new ServiceCollection();
        var parts = new RecordingParts();
        services.AddSingleton<Bazaar.Degradation.IDegradedParts>(parts);
        new SleepWakeComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var ct = TestContext.Current.CancellationToken;

        var schedules = Assert.IsType<UnavailableSleepScheduleStore>(provider.GetRequiredService<ISleepScheduleStore>());
        var transitions = Assert.IsType<UnavailableSleepTransitionStore>(provider.GetRequiredService<ISleepTransitionStore>());
        Assert.Empty(await schedules.ListAsync(ct));
        Assert.Empty(await transitions.RecentAsync("llama", 10, ct));
        await Assert.ThrowsAsync<Bazaar.Degradation.PartUnavailableException>(async () => await schedules.RemoveAsync(1, ct));
        Assert.Equal(["sleep-wake:schedule-store", "sleep-wake:transition-store"], parts.Snapshot().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task A_profile_registered_in_the_container_is_picked_up()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SleepFixture.Profile("llama"));
        services.AddSingleton<ISleepable>(new FakeSleepable("llama"));
        new SleepWakeComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.Equal(SleepState.Running, provider.GetRequiredService<ISleepStateReader>().Status("llama").State);
    }

    [Fact]
    public void Every_hosted_loop_in_the_module_names_a_watched_service()
    {
        var loop = typeof(SleepWakeLoop);

        Assert.Equal("sleep-wake.coordinator", loop.GetCustomAttributes(typeof(WatchedLoopAttribute), false).Cast<WatchedLoopAttribute>().Single().ServiceId);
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

    [Fact]
    public async Task The_audit_sink_writes_sleepwake_kinds_with_principal_actors_and_no_secrets()
    {
        var audit = new CapturingAudit();
        var f = new SleepFixture(sleepables: ["llama"]);
        var coordinator = new SleepCoordinator(
            f.Clock, f.Options, f.Transitions, f.Sleepables.Values, sinks: [new AuditSleepWakeEventSink(audit)]);
        coordinator.Register(SleepFixture.Profile());
        await coordinator.SleepNowAsync("llama", SleepFixture.Operator, "free the GPU", CancellationToken.None);
        await coordinator.EnsureAwakeAsync("llama", WakeReason.Request, Principal.Service("gateway"), CancellationToken.None);
        await coordinator.SleepNowAsync("llama", SleepFixture.Operator, "again", CancellationToken.None);
        await coordinator.ForceWakeAsync("llama", SleepFixture.Operator, "operator", CancellationToken.None);

        Assert.Equal(["sleepwake.slept", "sleepwake.woke", "sleepwake.slept", "sleepwake.force_wake", "sleepwake.woke"], audit.Entries.Select(e => e.Kind));
        Assert.Equal(["user:dom", "service:gateway", "user:dom", "user:dom", "user:dom"], audit.Entries.Select(e => e.Actor));
        Assert.All(audit.Entries, e => Assert.True(Principal.TryParse(e.Actor, out _)));
        Assert.Contains("\"trigger\":\"manual\"", audit.Entries[0].Payload, StringComparison.Ordinal);
    }

    [Fact]
    public void Policy_changes_audit_as_sleepwake_policy_changed()
    {
        Assert.Equal("sleepwake.policy.changed", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.PolicyChanged));
        Assert.Equal("sleepwake.pinned_awake", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.PinnedAwake));
        Assert.Equal("sleepwake.wake_failed", AuditSleepWakeEventSink.AuditKind(SleepWakeEventKinds.WakeFailed));
    }

    [Fact]
    public async Task A_sink_that_throws_never_stops_a_sleep_or_a_wake()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        var coordinator = new SleepCoordinator(
            f.Clock, f.Options, f.Transitions, f.Sleepables.Values, sinks: [new ThrowingSink(), f.Sink]);
        coordinator.Register(SleepFixture.Profile());

        await coordinator.SleepNowAsync("llama", SleepFixture.Operator, "x", CancellationToken.None);
        await coordinator.EnsureAwakeAsync("llama", WakeReason.Request, SleepFixture.Agent, CancellationToken.None);

        Assert.Equal(SleepState.Running, coordinator.Status("llama").State);
        Assert.NotEmpty(f.Sink.Events);
        Assert.True(coordinator.SinkFailures >= 2);
    }

    private sealed class ThrowingSink : ISleepWakeEventSink
    {
        public ValueTask PublishAsync(SleepWakeEvent evt, CancellationToken ct) => throw new InvalidOperationException("sink down");
    }
}

/// <summary>The module health contract (doc 75 section 5.13, doc 46 section 10.3).</summary>
public sealed class SleepWakeHealthContractTests
{
    private static SleepWakeModuleHealth Contract(SleepFixture? f = null)
    {
        f ??= new SleepFixture();
        return new SleepWakeModuleHealth(f.Coordinator, f.Clock, f.Options);
    }

    [Fact]
    public async Task The_contract_passes_the_kodo_contract_checks()
    {
        var violations = await ModuleHealthContractCheck.VerifyAsync("sleep-wake", () => Contract(), TestContext.Current.CancellationToken);

        Assert.True(violations.Count == 0, string.Join("; ", violations));
    }

    [Fact]
    public async Task The_self_test_really_runs_and_the_dependencies_are_soft_watchdog_and_kodo()
    {
        var health = Contract();

        var result = await health.SelfTestAsync(SelfTestScope.Quick, TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Pass, result.Status);
        Assert.True(result.Duration > TimeSpan.Zero);
        Assert.All(health.Dependencies, d => Assert.Equal(DependencyKind.Soft, d.Kind));
        Assert.Equal(["watchdog", "kodo"], health.Dependencies.Select(d => d.Id));
    }

    [Fact]
    public async Task Liveness_fails_when_the_loop_has_not_ticked_for_three_intervals_and_recovers_on_a_tick()
    {
        var f = new SleepFixture();
        var health = Contract(f);
        f.Clock.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(CancellationToken.None)).Status);

        f.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HealthStatus.Fail, (await health.LivenessAsync(CancellationToken.None)).Status);

        await f.TickAsync();
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(CancellationToken.None)).Status);
    }

    [Fact]
    public async Task A_sleeping_service_with_an_intact_path_is_ready_and_a_degraded_profile_warns()
    {
        var relay = new FakeProvider(ActivationMode.Relay);
        var f = new SleepFixture(providers: [relay], endpoints: new FakeEndpoints("llama"), sleepables: ["llama", "heavy"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.Relay]));
        await f.SleepAsync();
        var health = Contract(f);

        var ready = await health.ReadinessAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Pass, ready.Status);
        Assert.Equal("1", ready.Facts!["sleeping"]);

        f.Coordinator.Register(SleepFixture.Profile("heavy", activation: [ActivationMode.SocketUnit]));
        f.Idle();
        await f.TickAsync();
        Assert.Equal(HealthStatus.Warn, (await health.ReadinessAsync(CancellationToken.None)).Status);
    }
}

internal sealed class RecordingParts : Bazaar.Degradation.IDegradedParts
{
    private readonly List<Bazaar.Degradation.DegradedPart> _parts = [];

    public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new Bazaar.Degradation.DegradedPart(moduleId, part, missing));

    public IReadOnlyList<Bazaar.Degradation.DegradedPart> Snapshot() => _parts;
}
