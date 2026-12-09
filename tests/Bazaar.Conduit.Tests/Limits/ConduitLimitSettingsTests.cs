using System.Text.Json;
using Bazaar.Conduit.Limits;
using Bazaar.Conduit.Settings;
using Cdax.Conduit;
using Cdax.Conduit.Security;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Conduit.Tests.Limits;

public sealed class ConduitLimitSettingsTests
{
    private static readonly SettingActor _owner = new(Principal.User("owner"), SettingRole.Owner);

    private static SettingEvaluation Propose(SettingDefinition key, string json) =>
        key.Evaluate(_owner, JsonElement.Parse(json));

    private sealed class MapSettings(Dictionary<string, object> values) : IConduitSettings
    {
        public T Read<T>(string key, T defaultValue) => values.TryGetValue(key, out var value) ? (T)value : defaultValue;
    }

    [Fact]
    public void Every_doc_49_key_exists_and_is_in_the_contribution()
    {
        var names = ConduitSettings.All.Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
        var registry = SettingRegistry.Combine([], [new ConduitSettingContribution()]);

        foreach (var name in new[] { "conduit.lockout.threshold", "conduit.lockout.window", "conduit.lockout.base", "conduit.lockout.cap" })
        {
            Assert.Contains(name, names);
            Assert.True(registry.TryGet(name, out _));
        }

        foreach (var route in new[] { "sign-in", "read", "write", "webhook-ingress", "streaming", "file-upload" })
        {
            Assert.Contains($"conduit.rate.{route}.limit", names);
            Assert.Contains($"conduit.rate.{route}.window", names);
        }

        Assert.Equal(6, ConduitSettings.RateRoutes.Count);
    }

    [Fact]
    public void Defaults_match_doc_49_and_the_module_shipped_policy()
    {
        var bound = ConduitLimitBinder.Bind(new DefaultConduitSettings());

        Assert.Empty(bound.FloorViolations);
        Assert.Equal(ConduitLockoutPolicy.Shipped, bound.Lockout with { MaxTrackedSubjects = ConduitLockoutPolicy.Shipped.MaxTrackedSubjects });
        foreach (var route in Enum.GetValues<ConduitRouteClass>())
        {
            Assert.Equal(ConduitRateLimitPolicy.DefaultLimit(route), bound.Rate.SourceLimit(route));
        }
    }

    [Fact]
    public void Floor_constants_match_the_module()
    {
        Assert.Equal(ConduitAccessFloor.MaxFailureThreshold, ConduitSettings.MaxLockoutThreshold);
        Assert.Equal(ConduitAccessFloor.MaxLockoutCap, TimeSpan.FromSeconds(ConduitSettings.MaxLockoutCapSeconds));
        foreach (var route in ConduitSettings.RateRoutes)
        {
            Assert.Equal(ConduitRateFloor.MaxPerSecond(ConduitLimitBinder.RouteClass(route.Route)), route.MaxPerSecond);
        }
    }

    [Theory]
    [InlineData("5", SettingWriteOutcome.Accepted)]
    [InlineData("10", SettingWriteOutcome.Accepted)]
    [InlineData("1", SettingWriteOutcome.Accepted)]
    [InlineData("11", SettingWriteOutcome.Rejected)]
    [InlineData("0", SettingWriteOutcome.Rejected)]
    [InlineData("-1", SettingWriteOutcome.Rejected)]
    public void Lockout_threshold_may_not_pass_the_floor(string json, SettingWriteOutcome expected) =>
        Assert.Equal(expected, Propose(ConduitSettings.LockoutThreshold, json).Outcome);

    [Theory]
    [InlineData("86400", SettingWriteOutcome.Accepted)]
    [InlineData("3600", SettingWriteOutcome.Accepted)]
    [InlineData("86401", SettingWriteOutcome.Rejected)]
    [InlineData("0", SettingWriteOutcome.Rejected)]
    public void Lockout_cap_may_not_pass_24_hours(string json, SettingWriteOutcome expected) =>
        Assert.Equal(expected, Propose(ConduitSettings.LockoutCap, json).Outcome);

    [Theory]
    [InlineData("900", SettingWriteOutcome.Accepted)]
    [InlineData("0", SettingWriteOutcome.Rejected)]
    [InlineData("-5", SettingWriteOutcome.Rejected)]
    [InlineData("86401", SettingWriteOutcome.Rejected)]
    public void Lockout_backoff_must_exist(string json, SettingWriteOutcome expected) =>
        Assert.Equal(expected, Propose(ConduitSettings.LockoutBase, json).Outcome);

    [Theory]
    [InlineData("1", SettingWriteOutcome.Accepted)]
    [InlineData("86400", SettingWriteOutcome.Accepted)]
    [InlineData("0", SettingWriteOutcome.Rejected)]
    [InlineData("86401", SettingWriteOutcome.Rejected)]
    public void Lockout_window_is_bounded(string json, SettingWriteOutcome expected) =>
        Assert.Equal(expected, Propose(ConduitSettings.LockoutWindow, json).Outcome);

    [Fact]
    public void Rate_keys_refuse_values_past_the_route_ceiling_and_accept_tighter_ones()
    {
        var signIn = ConduitSettings.RateRoutes.Single(r => r.Route == "sign-in");

        Assert.Equal(SettingWriteOutcome.Accepted, Propose(signIn.Limit, "3").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Propose(signIn.Limit, "3600").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Propose(signIn.Limit, "3601").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Propose(signIn.Limit, "0").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Propose(signIn.Window, "0").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Propose(signIn.Window, "3601").Outcome);
    }

    [Fact]
    public void Every_rate_route_has_a_default_inside_its_own_floor()
    {
        foreach (var route in ConduitSettings.RateRoutes)
        {
            Assert.Null(ConduitSettings.CheckRateFloor(route, route.Limit.Default, route.Window.Default));
        }
    }

    [Fact]
    public void Rate_pair_check_refuses_a_rate_past_the_ceiling()
    {
        var signIn = ConduitSettings.RateRoutes.Single(r => r.Route == "sign-in");

        Assert.NotNull(ConduitSettings.CheckRateFloor(signIn, 100, 60));
        Assert.Null(ConduitSettings.CheckRateFloor(signIn, 60, 60));
        Assert.NotNull(ConduitSettings.CheckRateFloor(signIn, 0, 60));
    }

    [Fact]
    public void Binder_applies_tighter_operator_values()
    {
        var settings = new MapSettings(new()
        {
            ["conduit.lockout.threshold"] = 3,
            ["conduit.lockout.base"] = 60,
            ["conduit.lockout.cap"] = 600,
            ["conduit.rate.write.limit"] = 2,
            ["conduit.rate.write.window"] = 1,
        });

        var bound = ConduitLimitBinder.Bind(settings);

        Assert.Empty(bound.FloorViolations);
        Assert.Equal(3, bound.Lockout.Threshold);
        Assert.Equal(TimeSpan.FromSeconds(60), bound.Lockout.BaseLockout);
        Assert.Equal(TimeSpan.FromSeconds(600), bound.Lockout.Cap);
        Assert.Equal(new ConduitRateLimit(2, TimeSpan.FromSeconds(1)), bound.Rate.SourceLimit(ConduitRouteClass.Write));
    }

    [Fact]
    public void Binder_pulls_values_past_the_floor_back_and_reports_them()
    {
        var settings = new MapSettings(new()
        {
            ["conduit.lockout.threshold"] = 50,
            ["conduit.lockout.cap"] = 999_999,
            ["conduit.rate.sign-in.limit"] = 1000,
            ["conduit.rate.sign-in.window"] = 1,
        });

        var bound = ConduitLimitBinder.Bind(settings);

        Assert.NotEmpty(bound.FloorViolations);
        Assert.Empty(bound.Lockout.ValidateAgainstFloor());
        Assert.Empty(bound.Rate.ValidateAgainstFloor());
        Assert.Equal(ConduitAccessFloor.MaxFailureThreshold, bound.Lockout.Threshold);
        Assert.Equal(ConduitAccessFloor.MaxLockoutCap, bound.Lockout.Cap);
        Assert.True(bound.Rate.SourceLimit(ConduitRouteClass.SignIn).PerSecond <= ConduitRateFloor.MaxPerSecond(ConduitRouteClass.SignIn));
    }

    [Fact]
    public void Binder_restores_a_missing_backoff_and_keeps_base_under_the_cap()
    {
        var settings = new MapSettings(new()
        {
            ["conduit.lockout.base"] = 0,
            ["conduit.lockout.cap"] = 60,
        });

        var bound = ConduitLimitBinder.Bind(settings);

        Assert.NotEmpty(bound.FloorViolations);
        Assert.True(bound.Lockout.BaseLockout > TimeSpan.Zero);
        Assert.True(bound.Lockout.BaseLockout <= bound.Lockout.Cap);
    }

    [Fact]
    public void Component_registers_a_limiter_and_lockout_bound_from_settings()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConduitSettings>(new MapSettings(new() { ["conduit.lockout.threshold"] = 2 }));
        new ConduitComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var lockout = provider.GetRequiredService<ConduitAuthLockout>();
        var limiter = provider.GetRequiredService<ConduitRateLimiter>();

        Assert.Equal(2, lockout.Policy.Threshold);
        Assert.Equal(ConduitRateLimitPolicy.DefaultLimit(ConduitRouteClass.Read), limiter.Policy.SourceLimit(ConduitRouteClass.Read));
    }

    [Fact]
    public void Component_falls_back_to_shipped_policy_without_a_settings_adapter()
    {
        var services = new ServiceCollection();
        new ConduitComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.Equal(5, provider.GetRequiredService<ConduitAuthLockout>().Policy.Threshold);
    }

    [Fact]
    public void Wired_limiter_and_lockout_enforce_the_bound_policy()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConduitSettings>(new MapSettings(new()
        {
            ["conduit.lockout.threshold"] = 2,
            ["conduit.rate.read.limit"] = 1,
            ["conduit.rate.read.window"] = 10,
        }));
        new ConduitComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<ConduitRateLimiter>();
        var lockout = provider.GetRequiredService<ConduitAuthLockout>();
        var alice = new ConduitPrincipal("alice", ConduitPrincipalKind.Human);

        Assert.True(limiter.TryAcquire(new ConduitRateRequest(ConduitRouteClass.Read, alice, null)).IsAllowed);
        Assert.False(limiter.TryAcquire(new ConduitRateRequest(ConduitRouteClass.Read, alice, null)).IsAllowed);

        lockout.RecordResult(new ConduitSignInAttempt(alice, null), success: false);
        var second = lockout.RecordResult(new ConduitSignInAttempt(alice, null), success: false);
        Assert.False(second.IsAllowed);
    }
}
