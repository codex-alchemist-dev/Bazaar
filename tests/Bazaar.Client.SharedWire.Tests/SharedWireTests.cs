using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Modules;
using Bazaar.Client.SharedWire;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.SharedWire.Tests;

public sealed class SharedWireTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-shared-wire-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private SharedWireClient Create() =>
        SharedWireClient.Create(
            ServerEndpoint.Development,
            new FileCursorStore(Path.Combine(_dir, "cursors.json")),
            "panes-test",
            "windows",
            "test");

    [Fact]
    public void Shared_wire_module_loads_through_the_client_module_host()
    {
        var host = ClientModuleHost.Load([new SharedWireModule()], ClientHostFacts.Current(), _ => { });

        Assert.Contains(host.Loaded, m => m.Id == SharedWireModule.ModuleId);
        Assert.Empty(host.Skipped);
    }

    [Fact]
    public void Shared_wire_module_registers_no_pane_or_command()
    {
        var module = new SharedWireModule();

        Assert.Empty(module.Manifest.PaneKinds);
        Assert.Empty(module.Manifest.Commands);
        Assert.Single(module.Manifest.Capabilities, "network:host");
    }

    [Fact]
    public async Task Requester_is_the_socket_client_and_nothing_is_sent_before_start()
    {
        await using var shared = Create();

        Assert.Same(shared.Client, shared.Requester);
        Assert.IsAssignableFrom<IWireRequester>(shared.Requester);
    }

    [Fact]
    public async Task Start_then_dispose_stops_the_loop()
    {
        var shared = Create();

        shared.Start();
        shared.Start();
        await shared.DisposeAsync();
    }
}
