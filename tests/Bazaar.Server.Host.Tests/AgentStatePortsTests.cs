using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Quarantine;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using IAgentFreeze = Bazaar.Server.CodingPermissions.IAgentFreeze;
using InMemoryAgentFreeze = Bazaar.Server.CodingPermissions.InMemoryAgentFreeze;

namespace Bazaar.Server.Host.Tests;

public sealed class AgentStatePortsTests
{
    private static ServiceProvider Build(Action<IServiceCollection>? before = null)
    {
        var services = new ServiceCollection();
        before?.Invoke(services);
        services.AddSingleton<ISessionTaintStore>(new NoTaintStore());
        services.TryAddSingleton<IAgentFreeze, InMemoryAgentFreeze>();
        services.AddBazaarAgentStatePorts(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void A_host_with_the_harness_off_still_resolves_the_agent_state_reader()
    {
        using var provider = Build();

        Assert.NotNull(provider.GetRequiredService<IAgentStateReader>());
    }

    [Fact]
    public void With_no_quarantine_store_bound_every_agent_reads_as_quarantined()
    {
        using var provider = Build();

        Assert.IsType<UnconfiguredQuarantineStore>(provider.GetRequiredService<IQuarantineStore>());
        Assert.True(provider.GetRequiredService<IAgentStateReader>().IsQuarantined(Guid.NewGuid().ToString()));
    }

    [Fact]
    public void A_quarantine_store_bound_first_is_kept()
    {
        var store = new InMemoryQuarantineStore();
        using var provider = Build(s => s.AddSingleton<IQuarantineStore>(store));

        Assert.Same(store, provider.GetRequiredService<IQuarantineStore>());
    }

    private sealed class NoTaintStore : ISessionTaintStore
    {
        public Task<SessionTaint> LoadAsync(Guid sessionId, CancellationToken cancellationToken) => Task.FromResult(SessionTaint.Clean);

        public Task SaveAsync(Guid sessionId, SessionTaint taint, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
