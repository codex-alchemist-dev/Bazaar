using Bazaar.Server.VmTransport.Vsock;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport.Vsock.Tests;

/// <summary>The vsock provider's registration and component manifest. Nothing here opens a socket or resolves the vsock listener, so it runs on any OS.</summary>
public sealed class VsockRegistrationTests
{
    [Fact]
    public void The_provider_registers_a_vsock_listener_descriptor()
    {
        var services = new ServiceCollection();

        services.AddBazaarVmTransportVsock();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(Bazaar.Server.VmTransport.IGuestConnectionListener));
        Assert.Equal(Microsoft.Extensions.DependencyInjection.ServiceLifetime.Singleton, descriptor.Lifetime);
    }

    [Fact]
    public void The_provider_does_not_replace_a_listener_the_host_chose()
    {
        var chosen = new Bazaar.Server.VmTransport.LoopbackListener();
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.VmTransport.IGuestConnectionListener>(chosen);

        services.AddBazaarVmTransportVsock();
        using var provider = services.BuildServiceProvider();

        Assert.Same(chosen, provider.GetRequiredService<Bazaar.Server.VmTransport.IGuestConnectionListener>());
    }

    [Fact]
    public void The_component_manifest_names_the_vsock_provider()
    {
        var component = new VsockTransportComponent();

        Assert.Equal("vm-transport-vsock", VsockTransportComponent.ManifestDefinition.Id);
        Assert.Equal("0.1.0", VsockTransportComponent.ManifestDefinition.Version);
        Assert.Equal(["vm-transport"], VsockTransportComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["vm-transport:vsock"], VsockTransportComponent.ManifestDefinition.Provides);
        Assert.Same(VsockTransportComponent.ManifestDefinition, component.Manifest);
    }

    [Fact]
    public void The_component_adds_the_same_registration_as_the_extension()
    {
        var services = new ServiceCollection();

        new VsockTransportComponent().AddServices(services, new ConfigurationBuilder().Build());

        Assert.Single(services, d => d.ServiceType == typeof(Bazaar.Server.VmTransport.IGuestConnectionListener));
    }
}
