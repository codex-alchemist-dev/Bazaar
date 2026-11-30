using System.Text.Json;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>The <c>watchdog.*</c> keys and the timing floor (doc 75 section 5.11).</summary>
public sealed class WatchdogOptionsAndSettingsTests
{
    private static readonly SettingActor _operator = new(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator);
    private static readonly SettingRegistry _known = new(new WatchdogSettingContribution().Settings);

    private static SettingEvaluation Eval(string name, string json, SettingActor? actor = null)
    {
        Assert.True(_known.TryGet(name, out var definition));
        using var doc = JsonDocument.Parse(json);
        return definition!.Evaluate(actor ?? _operator, doc.RootElement);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => "Bazaar:Watchdog:" + v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void The_contribution_registers_exactly_the_four_keys_with_the_doc_defaults()
    {
        var names = new WatchdogSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            ["watchdog.check_interval_seconds", "watchdog.kick_interval_seconds", "watchdog.startup_grace_seconds", "watchdog.timeout_seconds"],
            names);
        Assert.Equal(15, WatchdogSettings.KickIntervalSeconds.Default);
        Assert.Equal(60, WatchdogSettings.TimeoutSeconds.Default);
        Assert.Equal(5, WatchdogSettings.CheckIntervalSeconds.Default);
        Assert.Equal(120, WatchdogSettings.StartupGraceSeconds.Default);
        Assert.All(WatchdogSettings.All, d =>
        {
            Assert.Equal(SettingScope.Install, d.Scope);
            Assert.Equal(SettingRole.Operator, d.WhoMayChange);
        });
    }

    [Theory]
    [InlineData("watchdog.kick_interval_seconds", "0", false)]
    [InlineData("watchdog.kick_interval_seconds", "3600", true)]
    [InlineData("watchdog.timeout_seconds", "1", false)]
    [InlineData("watchdog.timeout_seconds", "2", true)]
    [InlineData("watchdog.check_interval_seconds", "301", false)]
    [InlineData("watchdog.startup_grace_seconds", "-1", false)]
    [InlineData("watchdog.startup_grace_seconds", "0", true)]
    public void Each_key_enforces_its_bounds(string key, string json, bool accepted)
    {
        Assert.Equal(accepted ? SettingWriteOutcome.Accepted : SettingWriteOutcome.Rejected, Eval(key, json).Outcome);
    }

    [Fact]
    public void An_agent_may_not_change_a_watchdog_key()
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("watchdog.timeout_seconds", "120", new SettingActor(Cdax.Core.Principal.Agent("x"), SettingRole.None)).Outcome);
    }

    [Fact]
    public void Absent_configuration_keeps_the_safe_defaults()
    {
        var options = WatchdogOptions.FromConfiguration(Config());

        Assert.Equal((15, 60, 5, 120), (options.KickIntervalSeconds, options.TimeoutSeconds, options.CheckIntervalSeconds, options.StartupGraceSeconds));
    }

    [Fact]
    public void A_timeout_below_twice_the_interval_fails_at_start()
    {
        Assert.Throws<InvalidOperationException>(() => WatchdogOptions.FromConfiguration(Config(("KickIntervalSeconds", "30"), ("TimeoutSeconds", "59"))));
        Assert.Equal(60, WatchdogOptions.FromConfiguration(Config(("KickIntervalSeconds", "30"), ("TimeoutSeconds", "60"))).TimeoutSeconds);
    }

    [Fact]
    public void A_value_that_is_not_a_number_fails_at_start()
    {
        Assert.Throws<InvalidOperationException>(() => WatchdogOptions.FromConfiguration(Config(("TimeoutSeconds", "soon"))));
    }

    [Fact]
    public void A_per_service_timeout_override_obeys_the_same_floor()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WatchdogOptions.FromConfiguration(Config(("ServiceTimeoutSeconds:model-load", "10"))));

        var options = WatchdogOptions.FromConfiguration(Config(("ServiceTimeoutSeconds:model-load", "300")));
        Assert.Equal(300, options.Resolve(new WatchedServiceDescriptor("model-load", "gateway")).Timeout);
        Assert.Equal(60, options.Resolve(new WatchedServiceDescriptor("other", "gateway")).Timeout);
    }
}
