using Bazaar.Server.AgentSafety;
using Bazaar.Server.Vms;
using Bazaar.Server.Vms.Kvm;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;
using Bazaar.Server.Vms.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ModuleAgentVmDirectory = Bazaar.Server.Vms.Abstractions.IAgentVmDirectory;
using ModuleVmControl = Bazaar.Server.Vms.Abstractions.IVmControl;

namespace Bazaar.Server.Host.Tests;

/// <summary>The Vms module's cross-module ports (<c>Bazaar.Server.Vms.Abstractions</c>) as the host registers them. No database is contacted.</summary>
public sealed class VmsCrossModulePortsTests
{
    private static ServiceProvider Build(Dictionary<string, string?>? values = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values ?? []).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        new VmsPostgresComponent().AddServices(services, configuration);
        new VmsComponent().AddServices(services, configuration);
        new VmsKvmComponent().AddServices(services, configuration);
        // The agent pauser's directory belongs to agent safety, which builds it over the Vms repository.
        services.AddBazaarAgentSafetyModule(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Without_a_backend_the_directory_exists_and_the_control_port_does_not()
    {
        using var provider = Build();

        Assert.IsType<EnvironmentAgentVmDirectory>(provider.GetRequiredService<ModuleAgentVmDirectory>());
        Assert.Null(provider.GetService<ModuleVmControl>());
    }

    [Fact]
    public void With_a_configured_backend_the_control_port_goes_through_the_lifecycle_service()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Bazaar:Vms:Kvm:ImageDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-images"),
            ["Bazaar:Vms:Kvm:VmDirectory"] = Path.Combine(Path.GetTempPath(), "bazaar-vms"),
        });

        Assert.IsType<LifecycleVmControl>(provider.GetRequiredService<ModuleVmControl>());
        Assert.IsType<EnvironmentAgentVmDirectory>(provider.GetRequiredService<ModuleAgentVmDirectory>());
    }

    [Fact]
    public void The_agent_pausers_directory_is_a_different_service_and_is_still_registered()
    {
        using var provider = Build();

        var older = provider.GetRequiredService<Bazaar.Server.AgentSafety.Containment.IAgentVmDirectory>();
        Assert.NotSame((object)provider.GetRequiredService<ModuleAgentVmDirectory>(), older);
    }
}
