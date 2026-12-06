using Bazaar.Server.Settings;
using Cdax.Core;
using System.Text.Json;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Tests.Settings;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>
/// The <c>ryusei.*</c> settings from doc 38 (Settings table): each key is registered with its documented default, a stored value
/// reaches the caps the scheduler reads, and each documented floor refuses a looser value on write.
/// </summary>
public sealed class RyuseiSettingsTests
{
    private static readonly SettingActor _operator = new(Principal.User("operator-install"), SettingRole.Operator);
    private static readonly Guid _project = Guid.Parse("11111111-1111-7111-8111-111111111111");
    private static readonly DateTimeOffset _now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);

    private static (InMemorySettingStore Store, InMemorySettingAuditSink Sink) Open()
    {
        var sink = new InMemorySettingAuditSink();
        return (new InMemorySettingStore(new SettingRegistry(RyuseiSettings.All, BazaarSettingScopes.Catalogue), sink), sink);
    }

    [Theory]
    [InlineData("ryusei.min_interval", "\"PT5M\"")]
    [InlineData("ryusei.max_triggers_per_agent", "50")]
    [InlineData("ryusei.max_fires_per_day", "96")]
    [InlineData("ryusei.max_chain_depth", "3")]
    [InlineData("ryusei.cooldown_seconds", "60")]
    [InlineData("ryusei.auto_pause_after", "3")]
    [InlineData("ryusei.max_ping_fanout", "8")]
    [InlineData("ryusei.coworker_triggers", "\"allowed\"")]
    [InlineData("ryusei.bypass_curfew", "false")]
    [InlineData("ryusei.poll_seconds", "60")]
    [InlineData("ryusei.debounce_seconds", "30")]
    public void Each_registered_key_has_its_documented_default(string name, string defaultJson)
    {
        var definition = RyuseiSettings.All.Single(d => d.Name == name);

        Assert.Equal(defaultJson, definition.DefaultValueJson);
    }

    [Fact]
    public void The_registry_holds_the_eleven_keys_and_leaves_out_ping_mode_default()
    {
        var names = RyuseiSettings.All.Select(d => d.Name).ToArray();

        Assert.Equal(11, names.Length);
        Assert.DoesNotContain("ryusei.ping_mode_default", names);
        Assert.Equal(names.Length, names.Distinct().Count());
        // The composed registry rejects a duplicate name, so this also proves the set composes with the built-in keys.
        var registry = new SettingRegistry(RyuseiSettings.All, BazaarSettingScopes.Catalogue);
        Assert.True(registry.TryGet("ryusei.min_interval", out _));
    }

    [Fact]
    public async Task Unset_keys_read_the_shipped_defaults_through_the_source()
    {
        var (store, _) = Open();
        var source = new SettingStoreRyuseiLimitsSource(store, maxAgentWakesPerHour: 12);

        var limits = await source.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new RyuseiLimits { MaxAgentWakesPerHour = 12 }, limits);
        Assert.Equal(RyuseiDefaults.MinInterval, limits.MinInterval);
        Assert.Equal(RyuseiDefaults.MaxChainDepth, limits.MaxChainDepth);
    }

    [Fact]
    public async Task A_stored_value_is_the_one_the_source_reads()
    {
        var (store, _) = Open();
        await store.SetAsync(RyuseiSettings.CooldownSeconds, 120, _operator, "", TestContext.Current.CancellationToken);
        await store.SetAsync(RyuseiSettings.MinInterval, "PT10M", _operator, "", TestContext.Current.CancellationToken);
        await store.SetAsync(RyuseiSettings.MaxTriggersPerAgent, 7, _operator, "", TestContext.Current.CancellationToken);
        var source = new SettingStoreRyuseiLimitsSource(store, maxAgentWakesPerHour: 30);

        var limits = await source.GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(120, limits.CooldownSeconds);
        Assert.Equal(TimeSpan.FromMinutes(10), limits.MinInterval);
        Assert.Equal(7, limits.MaxTriggersPerAgent);
    }

    [Fact]
    public async Task A_stored_chain_depth_refuses_a_deeper_chain_at_creation()
    {
        var (store, _) = Open();
        await store.SetAsync(RyuseiSettings.MaxChainDepth, 1, _operator, "", TestContext.Current.CancellationToken);
        var limits = await new SettingStoreRyuseiLimitsSource(store, maxAgentWakesPerHour: 30).GetAsync(TestContext.Current.CancellationToken);

        var creator = RyuseiActor.ForAgent(Guid.NewGuid(), _project);
        var request = new RyuseiCreateRequest(
            creator,
            _project,
            [new RyuseiTargetInfo(Guid.NewGuid(), _project, true)],
            RyuseiTriggerKind.Timer,
            new RyuseiTimerTriggerSpec(_now.AddHours(1)),
            "check the build",
            null,
            RyuseiPingMode.None,
            ChainDepth: 2,
            RyuseiCoworkerTriggers.Allowed);

        var check = RyuseiTriggerRules.CheckCreate(request, limits);

        Assert.False(check.IsAllowed);
    }

    [Theory]
    [InlineData("ryusei.min_interval", "\"PT30S\"")]
    [InlineData("ryusei.min_interval", "\"soon\"")]
    [InlineData("ryusei.max_chain_depth", "4")]
    [InlineData("ryusei.max_chain_depth", "0")]
    [InlineData("ryusei.cooldown_seconds", "5")]
    [InlineData("ryusei.cooldown_seconds", "3601")]
    [InlineData("ryusei.auto_pause_after", "21")]
    [InlineData("ryusei.max_ping_fanout", "9")]
    [InlineData("ryusei.max_triggers_per_agent", "0")]
    [InlineData("ryusei.max_fires_per_day", "0")]
    [InlineData("ryusei.poll_seconds", "9")]
    [InlineData("ryusei.debounce_seconds", "-1")]
    public async Task A_value_past_a_documented_floor_is_refused_and_stores_nothing(string name, string proposed)
    {
        var (store, sink) = Open();

        var result = await store.SetJsonAsync(name, Json(proposed), _operator, "", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Rejected, result.Outcome);
        Assert.Null(store.StoredJson(name));
        Assert.Equal(SettingWriteOutcome.Rejected, Assert.Single(sink.Entries).Outcome);
    }

    [Theory]
    [InlineData("ryusei.min_interval", "\"PT1M\"")]
    [InlineData("ryusei.max_chain_depth", "1")]
    [InlineData("ryusei.cooldown_seconds", "10")]
    [InlineData("ryusei.max_ping_fanout", "1")]
    public async Task A_value_at_or_inside_a_floor_is_accepted(string name, string proposed)
    {
        var (store, _) = Open();

        var result = await store.SetJsonAsync(name, Json(proposed), _operator, "", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Accepted, result.Outcome);
    }

    [Fact]
    public async Task Coworker_triggers_is_an_owner_setting_so_an_operator_cannot_change_it()
    {
        var (store, _) = Open();
        var owner = new SettingActor(Principal.User("owner-dom"), SettingRole.Owner);

        var refused = await store.SetAsync(RyuseiSettings.CoworkerTriggers, RyuseiCoworkerTriggers.Off, _operator, _project.ToString(), TestContext.Current.CancellationToken);
        var accepted = await store.SetAsync(RyuseiSettings.CoworkerTriggers, RyuseiCoworkerTriggers.Off, owner, _project.ToString(), TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.Rejected, refused.Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, accepted.Outcome);
        Assert.Equal(RyuseiCoworkerTriggers.Off, await store.GetAsync(RyuseiSettings.CoworkerTriggers, _project.ToString(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Turning_the_curfew_bypass_on_is_held_for_owner_approval()
    {
        var (store, _) = Open();

        var result = await store.SetAsync(RyuseiSettings.BypassCurfew, true, _operator, "", TestContext.Current.CancellationToken);

        Assert.Equal(SettingWriteOutcome.PendingApproval, result.Outcome);
        Assert.Equal(ApprovalTier.Tier2, result.ApprovalTier);
        Assert.False(await store.GetAsync(RyuseiSettings.BypassCurfew, "", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_contribution_registers_the_keys_and_the_schedule_component_resolves_the_limits_from_the_store()
    {
        var (store, _) = Open();
        var services = new ServiceCollection();
        services.AddSingleton<ISettingStore>(store);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Runtime:Guard:WakesPerHour"] = "12" })
            .Build();
        new RyuseiScheduleComponent().AddServices(services, configuration);
        await store.SetAsync(RyuseiSettings.MaxFiresPerDay, 40, _operator, "", TestContext.Current.CancellationToken);

        using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<IRyuseiLimitsSource>();
        var limits = await source.GetAsync(TestContext.Current.CancellationToken);

        Assert.IsType<SettingStoreRyuseiLimitsSource>(source);
        Assert.Equal(40, limits.MaxFiresPerDay);
        Assert.Equal(12, limits.MaxAgentWakesPerHour);
        Assert.Equal(11, new RyuseiSettingContribution().Settings.Count);
    }

    [Fact]
    public async Task Without_a_settings_store_the_configured_caps_apply()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Ryusei:MaxChainDepth"] = "2" })
            .Build();
        new RyuseiScheduleComponent().AddServices(services, configuration);

        using var provider = services.BuildServiceProvider();
        var limits = await provider.GetRequiredService<IRyuseiLimitsSource>().GetAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, limits.MaxChainDepth);
    }
}
