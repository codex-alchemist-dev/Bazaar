using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.ModulePermissions;
using Bazaar.ModulePermissions.Fs;
using Bazaar.ModulePermissions.Http;
using Bazaar.ModulePermissions.Process;
using Bazaar.ModulePermissions.Secrets;
using Bazaar.Secrets;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.ModuleHost;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 48 section 1 enforcement, composed the way the host composes it: the five adapters are listed in the host's distribution
/// manifest, their components register the per-module factories, and a module that did not declare an access is refused while a
/// declared access works. The module permission set is put in force through the real registry.
/// </summary>
public sealed class ModulePermissionEnforcementTests : IDisposable
{
    private const string _module = "test.enforced";

    private static readonly string[] _adapters =
    [
        "module-permissions-fs", "module-permissions-http", "module-permissions-secrets",
        "module-permissions-process", "module-permissions-host-services",
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-modperm-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void The_host_ships_every_adapter_after_the_gate_they_depend_on()
    {
        var ids = HostComponents.All.Select(c => c.Manifest.Id).ToList();
        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        foreach (var adapter in _adapters)
        {
            Assert.Contains(adapter, ids);
            Assert.True(order.IndexOf("module-permissions") < order.IndexOf(adapter), adapter);
        }
    }

    [Fact]
    public async Task A_declared_access_works_and_an_undeclared_one_is_refused_and_audited()
    {
        var ct = TestContext.Current.CancellationToken;
        var sink = new Sink();
        var store = new CountingStore();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer, ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"), ct);
        }, ct);

        Directory.CreateDirectory(Path.Combine(_root, "local"));
        var dotnet = Environment.ProcessPath!;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{ModuleFsComponent.RootsSection}:local"] = Path.Combine(_root, "local"),
            [$"{ModuleProcessComponent.ProgramsSection}:tools/self:Executable"] = dotnet,
            [$"{ModuleProcessComponent.ProgramsSection}:tools/self:WorkingDirectory"] = _root,
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IModulePermissionDenialSink>(sink);
        services.AddSingleton<ISecretStore>(store);
        services.AddBazaarModulePermissions();
        foreach (var component in HostComponents.All.Where(c => _adapters.Contains(c.Manifest.Id)))
        {
            component.AddServices(services, config);
        }

        await using var provider = services.BuildServiceProvider();
        var summary = provider.GetRequiredService<IModulePermissionRegistry>().Activate(
            _module, ["fs:local/*", "network:127.0.0.1", "secret:test/*", "process:tools/self", "data.read:kanban"]);
        Assert.Empty(summary.Ignored);

        // File system: declared root works, an undeclared root is refused.
        var fs = provider.GetRequiredService<ModuleFileSystemFactory>().CreateFor(_module);
        await fs.WriteAllBytesAsync("local/a.txt", "hi"u8.ToArray(), ct);
        Assert.Equal("hi"u8.ToArray(), await fs.ReadAllBytesAsync("local/a.txt", ct));
        Assert.ThrowsAny<Exception>(() => fs.Exists("cache/a.txt"));

        // HTTP: the declared host works, another host is refused before any connection.
        using var http = new HttpClient(provider.GetRequiredService<ModuleHttpHandlerFactory>().CreateHandlerFor(_module), disposeHandler: true);
        Assert.Equal("ok", await http.GetStringAsync($"http://127.0.0.1:{port}/", ct));
        await Assert.ThrowsAnyAsync<Exception>(() => http.GetStringAsync("http://example.invalid/", ct));

        // Secrets: the declared name reaches the store, an undeclared one never does.
        var secrets = provider.GetRequiredService<ModuleSecretReaderFactory>().CreateFor(_module);
        using (await secrets.ReadAsync("test/key", ct))
        {
        }

        Assert.Equal(1, store.Reads);
        await Assert.ThrowsAnyAsync<Exception>(() => secrets.ReadAsync("other/key", ct));
        Assert.Equal(1, store.Reads);

        // Process: the declared catalog program runs, an undeclared name is refused.
        var runner = provider.GetRequiredService<ModuleProcessRunnerFactory>().CreateFor(_module);
        var result = await runner.RunAsync("tools/self", ["--version"], null, ct);
        Assert.False(result.TimedOut);
        await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync("tools/other", [], null, ct));

        // Host services: data.read is declared, data.write is not (a read grant never allows a write).
        var host = provider.GetRequiredService<IModuleHostServicesFactory>().CreateFor(_module);
        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () =>
            await host.Data.WriteAsync(new ModuleDataWriteRequest("kanban", "cards", "1", default), ct));
        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () =>
            await host.Gc.PostAsync(new ModuleGcPost(Guid.NewGuid(), "m1", "hello"), ct));

        Assert.Contains(sink.Denials, d => d.ModuleId == _module);
        Assert.True(sink.Denials.Count >= 6, $"expected an audited denial per refusal, saw {sink.Denials.Count}");
    }

    [Fact]
    public async Task A_module_that_is_not_running_is_refused_everything()
    {
        var ct = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddSingleton<IModulePermissionDenialSink>(new Sink());
        services.AddSingleton<ISecretStore>(new CountingStore());
        services.AddBazaarModulePermissions();
        var config = new ConfigurationBuilder().Build();
        foreach (var component in HostComponents.All.Where(c => _adapters.Contains(c.Manifest.Id)))
        {
            component.AddServices(services, config);
        }

        await using var provider = services.BuildServiceProvider();
        var host = provider.GetRequiredService<IModuleHostServicesFactory>().CreateFor("test.never-started");

        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () =>
            await host.Data.ReadAsync(new ModuleDataReadRequest("kanban", "cards"), ct));
    }

    private sealed class Sink : IModulePermissionDenialSink
    {
        private readonly Lock _lock = new();

        public List<ModulePermissionDenial> Denials { get; } = [];

        public void Record(ModulePermissionDenial denial)
        {
            lock (_lock)
            {
                Denials.Add(denial);
            }
        }
    }

    private sealed class CountingStore : ISecretStore
    {
        public int Reads { get; private set; }

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(new SecretValue("s3cret"u8));
        }

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
    }
}
