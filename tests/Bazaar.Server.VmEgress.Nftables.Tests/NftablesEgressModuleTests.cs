using Bazaar.Server.VmEgress.Enforcers;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Nftables.Tests;

public class NftablesEgressModuleTests
{
    private static readonly EgressTarget _target = new(["vm1"], "tap0");

    private static ServiceCollection Services(bool withResolver = true)
    {
        var services = new ServiceCollection();
        if (withResolver)
        {
            services.AddSingleton<IEgressTargetResolver>(new FakeResolver(_target));
        }

        return services;
    }

    [Fact]
    public void Registering_the_nftables_module_gives_the_nftables_enforcer()
    {
        var services = Services().AddBazaarVmEgressNftables();

        using var sp = services.BuildServiceProvider();

        Assert.IsType<NftablesEgressEnforcer>(sp.GetRequiredService<IEgressEnforcer>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_replaces_the_unavailable_default_whichever_order_the_modules_are_added(bool enforcersFirst)
    {
        var services = Services();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new NullAudit());
        if (enforcersFirst)
        {
            services.AddBazaarVmEgressNftables();
            services.AddBazaarVmEgress();
        }
        else
        {
            services.AddBazaarVmEgress();
            services.AddBazaarVmEgressNftables();
        }

        using var sp = services.BuildServiceProvider();

        Assert.Single(services, d => d.ServiceType == typeof(IEgressEnforcer));
        Assert.IsType<NftablesEgressEnforcer>(sp.GetRequiredService<IEgressEnforcer>());
    }

    [Fact]
    public async Task Without_a_resolver_resolving_works_but_every_call_throws()
    {
        var services = Services(withResolver: false).AddBazaarVmEgressNftables();
        using var sp = services.BuildServiceProvider();

        var enforcer = sp.GetRequiredService<IEgressEnforcer>();

        Assert.IsType<UnavailableEgressEnforcer>(enforcer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => enforcer.ApplyAsync("a1", Samples.Rules()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => enforcer.BlockAllAsync("a1"));
    }

    [Fact]
    public void Default_runners_are_registered_and_a_host_override_wins()
    {
        var own = new FakeHostRunner();
        var services = Services();
        services.AddSingleton<IHostCommandRunner>(own);
        services.AddBazaarVmEgressNftables();

        using var sp = services.BuildServiceProvider();

        Assert.Same(own, sp.GetRequiredService<IHostCommandRunner>());
        Assert.IsType<NftRootCommandRunner>(sp.GetRequiredService<IRootCommandRunner>());
        using var plain = Services().AddBazaarVmEgressNftables().BuildServiceProvider();
        Assert.IsType<ProcessHostCommandRunner>(plain.GetRequiredService<IHostCommandRunner>());
    }

    private sealed class NullAudit : Bazaar.Server.Security.Audit.IAuditLog
    {
        public Task AppendAsync(Bazaar.Server.Security.Audit.AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }
}
