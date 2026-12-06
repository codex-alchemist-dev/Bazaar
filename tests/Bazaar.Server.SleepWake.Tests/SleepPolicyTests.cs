using Cdax.Core;

namespace Bazaar.Server.SleepWake.Tests;

/// <summary>Fail closed, the never-sleep floor, operator policy and activation providers (doc 75 sections 5.3 and 5.4).</summary>
public sealed class SleepPolicyTests
{
    private static readonly string[] _floor =
        ["watchdog", "sleep-wake", "kodo", "kodo-sentinel", "identity", "audit", "gc-log-writer", "managed-database", "cache-presence"];

    [Fact]
    public void A_service_with_no_profile_never_sleeps_and_says_why()
    {
        var f = new SleepFixture();

        var status = f.Coordinator.Status("mystery");

        Assert.Equal(SleepState.NeverSleeps, status.State);
        Assert.Contains("no sleep profile", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_service_with_no_profile_cannot_be_slept_and_waking_it_is_a_no_op()
    {
        var f = new SleepFixture();

        await f.WakeAsync("mystery");
        await Assert.ThrowsAsync<SleepRefusedException>(async () =>
            await f.Coordinator.SleepNowAsync("mystery", SleepFixture.Operator, "x", CancellationToken.None));
    }

    [Theory]
    [InlineData("watchdog")]
    [InlineData("sleep-wake")]
    [InlineData("kodo")]
    [InlineData("kodo-sentinel")]
    [InlineData("identity")]
    [InlineData("audit")]
    [InlineData("gc-log-writer")]
    [InlineData("managed-database")]
    [InlineData("cache-presence")]
    public async Task A_floor_service_never_sleeps_whatever_its_profile_says(string id)
    {
        var f = new SleepFixture(sleepables: [id]);
        f.Coordinator.Register(SleepFixture.Profile(id));

        f.Idle(10_000);
        await f.TickAsync();

        Assert.Equal(SleepState.NeverSleeps, f.State(id));
        Assert.Equal("never-sleep floor", f.Coordinator.Status(id).Reason);
        Assert.Empty(f.Sleepables[id].Calls);
        Assert.Equal(SetPolicyResult.RejectedFloor, await f.Scheduler.SetPolicyAsync(id, SleepPolicy.IdleTimeout, SleepFixture.Operator, CancellationToken.None));
    }

    [Fact]
    public void The_floor_list_is_exactly_the_one_in_the_doc()
    {
        Assert.Equal(_floor.Order(StringComparer.Ordinal), SleepFloor.NeverSleep.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_module_floor_id_is_also_caught_through_the_profiles_module_id()
    {
        var f = new SleepFixture(sleepables: ["x"]);
        f.Coordinator.Register(SleepFixture.Profile("x") with { ModuleId = "kodo" });

        Assert.Equal(SleepState.NeverSleeps, f.State("x"));
    }

    [Fact]
    public void A_profile_that_allows_nothing_never_sleeps()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(allowed: []));

        Assert.Equal(SleepState.NeverSleeps, f.State());
    }

    [Fact]
    public void A_profile_that_allows_only_never_never_sleeps()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(allowed: [SleepPolicy.Never]));

        Assert.Equal(SleepState.NeverSleeps, f.State());
    }

    [Fact]
    public void A_profile_with_no_sleepable_adapter_never_sleeps()
    {
        var f = new SleepFixture();
        f.Coordinator.Register(SleepFixture.Profile());

        var status = f.Coordinator.Status("llama");

        Assert.Equal(SleepState.NeverSleeps, status.State);
        Assert.Contains("ISleepable", status.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_shipped_default_is_never_unless_the_module_says_otherwise()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(defaultPolicy: SleepPolicy.Never));

        Assert.Equal(SleepPolicy.Never, f.Coordinator.Status("llama").Policy);
        Assert.Equal(SleepState.Running, f.State());
    }

    [Fact]
    public async Task A_service_whose_policy_is_never_is_not_slept_when_idle()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(defaultPolicy: SleepPolicy.Never));

        f.Idle(10_000);
        await f.TickAsync();

        Assert.Equal(SleepState.Running, f.State());
    }

    [Fact]
    public void An_operator_policy_the_module_allows_takes_effect_and_one_it_does_not_allow_is_ignored()
    {
        var allowed = new SleepFixture(
            new SleepWakeOptions { Enabled = true, Policies = new Dictionary<string, SleepPolicy> { ["llama"] = SleepPolicy.ScheduledOnly } },
            sleepables: ["llama"]);
        allowed.Coordinator.Register(SleepFixture.Profile());
        Assert.Equal(SleepPolicy.ScheduledOnly, allowed.Coordinator.Status("llama").Policy);

        var denied = new SleepFixture(
            new SleepWakeOptions { Enabled = true, Policies = new Dictionary<string, SleepPolicy> { ["llama"] = SleepPolicy.ScheduledOnly } },
            sleepables: ["llama"]);
        denied.Coordinator.Register(SleepFixture.Profile(allowed: [SleepPolicy.IdleTimeout]));
        Assert.Equal(SleepPolicy.Never, denied.Coordinator.Status("llama").Policy);
    }

    [Fact]
    public async Task Changing_policy_is_audited_as_an_event_and_never_enables_what_the_module_did_not_declare()
    {
        var f = new SleepFixture(sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(allowed: [SleepPolicy.IdleTimeout]));

        Assert.Equal(SetPolicyResult.RejectedNotAllowed, await f.Scheduler.SetPolicyAsync("llama", SleepPolicy.ScheduledOnly, SleepFixture.Operator, CancellationToken.None));
        Assert.Equal(SetPolicyResult.RejectedNoProfile, await f.Scheduler.SetPolicyAsync("ghost", SleepPolicy.IdleTimeout, SleepFixture.Operator, CancellationToken.None));
        Assert.Empty(f.Sink.Of(SleepWakeEventKinds.PolicyChanged));

        Assert.Equal(SetPolicyResult.Applied, await f.Scheduler.SetPolicyAsync("llama", SleepPolicy.Never, SleepFixture.Operator, CancellationToken.None));
        var changed = Assert.Single(f.Sink.Of(SleepWakeEventKinds.PolicyChanged));
        Assert.Equal("user:dom", changed.Actor.ToString());
    }

    [Fact]
    public async Task The_idle_timeout_comes_from_the_profile_unless_the_operator_sets_one_and_never_below_one_minute()
    {
        var f = new SleepFixture(
            new SleepWakeOptions { Enabled = true, IdleTimeoutMinutes = new Dictionary<string, int> { ["llama"] = 5 } }, sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile());

        f.Idle(6);
        await f.TickAsync();

        Assert.Equal(SleepState.Sleeping, f.State());

        var tiny = new SleepFixture(sleepables: ["llama"]);
        tiny.Coordinator.Register(SleepFixture.Profile(idle: TimeSpan.FromSeconds(1)));
        tiny.Clock.Advance(TimeSpan.FromSeconds(30));
        await tiny.TickAsync();
        Assert.Equal(SleepState.Running, tiny.State());
    }

    [Fact]
    public async Task The_first_activation_mode_with_a_usable_provider_wins()
    {
        var relay = new FakeProvider(ActivationMode.Relay, usable: true);
        var unit = new FakeProvider(ActivationMode.SocketUnit, usable: false);
        var f = new SleepFixture(providers: [relay, unit], endpoints: new FakeEndpoints("llama"), sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.SocketUnit, ActivationMode.Relay]));

        await f.SleepAsync();

        Assert.Equal(["llama"], relay.Installed);
        Assert.Empty(unit.Installed);
    }

    [Fact]
    public async Task A_service_whose_only_mode_has_no_usable_provider_never_sleeps_and_says_so_then_recovers_when_one_appears()
    {
        var relay = new FakeProvider(ActivationMode.Relay, usable: false);
        var f = new SleepFixture(providers: [relay], endpoints: new FakeEndpoints("llama"), sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.Relay]));
        f.Idle();

        await f.TickAsync();

        var status = f.Coordinator.Status("llama");
        Assert.Equal(SleepState.NeverSleeps, status.State);
        Assert.Contains("no usable activation provider", status.Reason, StringComparison.Ordinal);
        Assert.Empty(f.Sleepables["llama"].Calls);

        relay.Usable = true;
        await f.TickAsync();
        Assert.Equal(SleepState.Running, f.State());
        await f.TickAsync();
        Assert.Equal(SleepState.Sleeping, f.State());
    }

    [Fact]
    public async Task A_provider_with_no_endpoint_for_the_service_is_not_usable()
    {
        var relay = new FakeProvider(ActivationMode.Relay);
        var f = new SleepFixture(providers: [relay], endpoints: new FakeEndpoints(), sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.Relay]));
        f.Idle();

        await f.TickAsync();

        Assert.Equal(SleepState.NeverSleeps, f.State());
        Assert.Empty(relay.Installed);
    }

    [Fact]
    public async Task The_relay_is_installed_once_not_on_every_sleep()
    {
        var relay = new FakeProvider(ActivationMode.Relay);
        var f = new SleepFixture(providers: [relay], endpoints: new FakeEndpoints("llama"), sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.Relay]));

        await f.SleepAsync();
        await f.WakeAsync();
        await f.SleepAsync();

        Assert.Single(relay.Installed);
    }

    [Fact]
    public async Task A_sleeping_service_whose_activation_path_breaks_is_reported_unavailable_by_health()
    {
        var relay = new FakeProvider(ActivationMode.Relay);
        var f = new SleepFixture(providers: [relay], endpoints: new FakeEndpoints("llama"), sleepables: ["llama"]);
        f.Coordinator.Register(SleepFixture.Profile(activation: [ActivationMode.Relay]));
        await f.SleepAsync();
        var health = new SleepWakeModuleHealth(f.Coordinator, f.Clock, f.Options);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);

        relay.Usable = false;
        await f.TickAsync();

        var result = await health.ReadinessAsync(CancellationToken.None);
        Assert.Equal(Cdax.Kodo.Modules.HealthStatus.Fail, result.Status);
        Assert.Equal("activation_unavailable", result.Reason);
    }
}
