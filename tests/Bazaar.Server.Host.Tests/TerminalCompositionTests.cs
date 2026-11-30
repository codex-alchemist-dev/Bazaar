using Bazaar.Server.Host.Composition;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.Terminal.Vms;
using Bazaar.Server.Terminal.Wire;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host loads the server terminal module and its VM adapter (doc 55, section 4; doc 16, C31). The broker the wire layer will feed is
/// resolved through the host, and it stays fail closed while no VM backend provides a guest PTY channel.
/// </summary>
public sealed class TerminalCompositionTests
{
    private static readonly TerminalCaller _agent = new("agent-one", IsOwner: false, IsAgent: true);

    [Fact]
    public void The_terminal_components_are_listed_once_and_the_vm_adapter_starts_after_the_broker()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        Assert.Single(manifests, m => m.Id == "terminal");
        Assert.Single(manifests, m => m.Id == "terminal-vms");
        Assert.Single(manifests, m => m.Id == "terminal-wire");

        var listed = manifests.Select(m => m.Id).ToList();
        Assert.True(listed.IndexOf("terminal") < listed.IndexOf("terminal-vms"));
        Assert.True(listed.IndexOf("terminal") < listed.IndexOf("terminal-wire"));
        var ordered = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        Assert.True(ordered.IndexOf("terminal") < ordered.IndexOf("terminal-vms"));
    }

    [Fact]
    public void The_host_resolves_the_broker_over_the_vm_channel_not_the_no_backend_default()
    {
        using var host = BuildHost();

        var broker = host.Services.GetRequiredService<ITerminalBroker>();

        Assert.NotNull(broker);
        Assert.IsType<VmGuestPtyChannel>(host.Services.GetRequiredService<IGuestPtyChannel>());
        Assert.Same(broker, host.Services.GetRequiredService<ITerminalBroker>());
        Assert.Empty(broker.List(_agent));
    }

    [Fact]
    public void The_host_resolves_the_terminal_stream_handler_gate_and_vm_target_resolver()
    {
        using var host = BuildHost();

        Assert.Equal("pane.frame", host.Services.GetRequiredService<PaneFrameHandler>().Type);
        Assert.IsType<PaneStreamGate>(Assert.Single(host.Services.GetServices<IStreamPrefixGate>()));
        Assert.IsType<VmTerminalTargetResolver>(host.Services.GetRequiredService<ITerminalTargetResolver>());
    }

    [Fact]
    public async Task Without_a_vm_backend_the_broker_refuses_every_open()
    {
        using var host = BuildHost();
        var channel = host.Services.GetRequiredService<IGuestPtyChannel>();
        var broker = host.Services.GetRequiredService<ITerminalBroker>();

        var (result, terminal) = await broker.OpenAsync(_agent, "agent-one", "vm-one", 80, 24, TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.Null(terminal);
        if (!channel.IsAvailable)
        {
            Assert.Equal(TerminalRefusal.NoBackend, result.Refusal);
        }
    }

    private static IHost BuildHost()
    {
        const string dbEnv = "BAZAAR_HOST_TERMINAL_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_TERMINAL_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-terminal-test");

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-terminal-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
        });
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        // This test resolves only terminal services, so it does not validate the whole host graph (the host graph tests do that).
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = false }));
        return builder.Build();
    }
}
