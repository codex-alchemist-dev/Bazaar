using Cdax.Core;
using System.Text.Json;
using Bazaar.Server.BrowserPool.Abstractions;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

/// <summary>Doc 59 section 7 (DECIDED): browser.placement.anonymous is agent_vm or pool_vm; account is fixed; host placement is not offered.</summary>
public sealed class BrowserSettingsTests
{
    private static readonly SettingActor _operator = new(Principal.User("operator-dom"), SettingRole.Operator);

    private static SettingEvaluation Eval(SettingDefinition definition, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(_operator, doc.RootElement);
    }

    [Fact]
    public void Both_keys_are_in_the_known_registry_with_the_documented_defaults()
    {
        Assert.True(BuiltInSettingRegistries.Known.TryGet("browser.placement.anonymous", out var anonymous));
        Assert.True(BuiltInSettingRegistries.Known.TryGet("browser.placement.account", out var account));
        Assert.Equal(BrowserPlacement.PoolVm, BrowserSettings.PlacementAnonymous.Default);
        Assert.Equal("agent_vm", BrowserSettings.PlacementAccount.Default);
        Assert.NotNull(anonymous);
        Assert.NotNull(account);
    }

    [Theory]
    [InlineData("\"agent_vm\"")]
    [InlineData("\"pool_vm\"")]
    public void Anonymous_placement_accepts_the_two_documented_values(string json) =>
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(BrowserSettings.PlacementAnonymous, json).Outcome);

    [Theory]
    [InlineData("\"host\"")]
    [InlineData("\"host_vm\"")]
    [InlineData("\"\"")]
    [InlineData("7")]
    [InlineData("null")]
    public void Anonymous_placement_refuses_host_and_anything_else(string json) =>
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(BrowserSettings.PlacementAnonymous, json).Outcome);

    [Fact]
    public void Account_placement_is_fixed_to_agent_vm()
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(BrowserSettings.PlacementAccount, "\"agent_vm\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(BrowserSettings.PlacementAccount, "\"pool_vm\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(BrowserSettings.PlacementAccount, "\"host\"").Outcome);
    }

    [Fact]
    public async Task The_store_backed_source_reads_the_stored_value_and_defaults_to_pool_vm()
    {
        var store = new InMemorySettingStore(BuiltInSettingRegistries.Known, new NullAudit());
        var source = new SettingStoreBrowserPlacementSource(store);

        Assert.Equal(BrowserPlacement.PoolVm, await source.GetAnonymousAsync(TestContext.Current.CancellationToken));

        var write = await store.SetAsync(BrowserSettings.PlacementAnonymous, BrowserPlacement.AgentVm, _operator, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(SettingWriteOutcome.Accepted, write.Outcome);
        Assert.Equal(BrowserPlacement.AgentVm, await source.GetAnonymousAsync(TestContext.Current.CancellationToken));
    }

    private sealed class NullAudit : ISettingAuditSink
    {
        public Task AppendAsync(SettingChangeAudit change, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
