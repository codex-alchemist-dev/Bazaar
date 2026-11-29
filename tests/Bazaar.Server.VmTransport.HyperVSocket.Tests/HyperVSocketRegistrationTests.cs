using Bazaar.Server.VmTransport.HyperVSocket;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmTransport.HyperVSocket.Tests;

/// <summary>The Hyper-V socket provider's registration and component manifest. Nothing here opens a socket, so it runs on any OS.</summary>
public sealed class HyperVSocketRegistrationTests
{
    private const string _stored = "11111111-2222-3333-4444-555555555555";

    [Fact]
    public async Task The_provider_registers_a_setting_backed_listener_and_the_setting_contribution()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        services.AddSingleton<IHyperVServiceGuidSource>(new StaticSource(_stored));

        services.AddBazaarVmTransportHyperVSocket();
        await using var provider = services.BuildServiceProvider();

        var listener = provider.GetRequiredService<IGuestConnectionListener>();
        Assert.IsType<SettingBackedHvSocketListener>(listener);
        Assert.Equal(GuestTransportKind.HvSocket, listener.Kind);
        Assert.Contains(provider.GetServices<ISettingContribution>(), c => c is VmTransportSettingContribution);
    }

    [Fact]
    public void The_provider_does_not_replace_a_listener_the_host_chose()
    {
        var chosen = new LoopbackListener();
        var services = new ServiceCollection();
        services.AddSingleton<IGuestConnectionListener>(chosen);

        services.AddBazaarVmTransportHyperVSocket();
        using var provider = services.BuildServiceProvider();

        Assert.Same(chosen, provider.GetRequiredService<IGuestConnectionListener>());
    }

    [Fact]
    public void The_component_manifest_names_the_hyperv_socket_provider()
    {
        var component = new HyperVSocketTransportComponent();

        Assert.Equal("vm-transport-hyperv-socket", HyperVSocketTransportComponent.ManifestDefinition.Id);
        Assert.Equal("0.1.0", HyperVSocketTransportComponent.ManifestDefinition.Version);
        Assert.Equal(["vm-transport"], HyperVSocketTransportComponent.ManifestDefinition.DependsOn);
        Assert.Equal(["vm-transport:hyperv-socket"], HyperVSocketTransportComponent.ManifestDefinition.Provides);
        Assert.Same(HyperVSocketTransportComponent.ManifestDefinition, component.Manifest);
    }

    [Fact]
    public async Task The_component_adds_the_same_registrations_as_the_extension()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        services.AddSingleton<IHyperVServiceGuidSource>(new StaticSource(_stored));

        new HyperVSocketTransportComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<SettingBackedHvSocketListener>(provider.GetRequiredService<IGuestConnectionListener>());
    }

    /// <summary>A source that always returns one stored value.</summary>
    private sealed class StaticSource(string value) : IHyperVServiceGuidSource
    {
        public ValueTask<System.Text.Json.JsonElement?> ReadAsync(CancellationToken ct) =>
            ValueTask.FromResult<System.Text.Json.JsonElement?>(System.Text.Json.JsonSerializer.SerializeToElement(value));
    }
}
