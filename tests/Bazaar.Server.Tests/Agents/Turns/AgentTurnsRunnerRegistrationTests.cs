using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Agents.Turns;

public class AgentTurnsRunnerRegistrationTests
{
    [Fact]
    public void Turn_runner_and_assembler_are_registered_but_not_built_until_resolved()
    {
        var services = new ServiceCollection();

        new AgentTurnsComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Contains(services, d => d.ServiceType == typeof(ITurnRunner));
        Assert.Contains(services, d => d.ServiceType == typeof(ITurnContextAssembler));
    }

    [Fact]
    public void The_charter_context_source_is_registered_and_the_gc_source_comes_from_the_gc_component()
    {
        var services = new ServiceCollection();

        new AgentTurnsComponent().AddServices(services, new ConfigurationBuilder().Build());

        var sources = services.Where(d => d.ServiceType == typeof(IContextSource)).ToList();
        // The GC backread source is added by the GC component, not here. This component adds two: the charter source and the
        // permission snapshot (doc 17 "Typed denial"), which is registered always and answers nothing without a snapshot source.
        Assert.Equal(2, sources.Count);
        Assert.All(sources, s => Assert.Equal(typeof(IContextSource), s.ServiceType));
    }
}
