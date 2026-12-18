using Bazaar.Server.Agents.Settings;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

/// <summary><c>runtime.harness_profile</c> (doc 06 "Harness profiles", item 2): per agent, set by the owner, guided by default.</summary>
public sealed class HarnessProfileSettingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_owner_sets_one_agents_profile_and_every_other_agent_stays_guided()
    {
        Assert.Equal(BazaarSettingScopes.Agent, AgentRuntimeSettings.HarnessProfileKey.Scope);
        var store = new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new AgentRuntimeSettingContribution()]), new InMemorySettingAuditSink());
        var freehand = Guid.CreateVersion7();
        var owner = new SettingActor(Principal.User("owner"), SettingRole.Owner);

        var write = await store.SetAsync(AgentRuntimeSettings.HarnessProfileKey, HarnessProfile.Freehand, owner, freehand.ToString("D"), Ct);
        var source = new SettingsHarnessProfileSource(store);

        Assert.Equal(SettingWriteOutcome.Accepted, write.Outcome);
        Assert.Equal(HarnessProfile.Freehand, await source.GetAsync(freehand, Ct));
        Assert.Equal(HarnessProfile.Guided, await source.GetAsync(Guid.CreateVersion7(), Ct));
    }

    [Fact]
    public async Task An_operator_cannot_set_an_agents_profile()
    {
        var store = new InMemorySettingStore(BuiltInSettingRegistries.WithContributions([new AgentRuntimeSettingContribution()]), new InMemorySettingAuditSink());
        var agent = Guid.CreateVersion7();

        var write = await store.SetAsync(AgentRuntimeSettings.HarnessProfileKey, HarnessProfile.Freehand, new SettingActor(Principal.User("op"), SettingRole.Operator), agent.ToString("D"), Ct);

        Assert.NotEqual(SettingWriteOutcome.Accepted, write.Outcome);
        Assert.Equal(HarnessProfile.Guided, await new SettingsHarnessProfileSource(store).GetAsync(agent, Ct));
    }
}
