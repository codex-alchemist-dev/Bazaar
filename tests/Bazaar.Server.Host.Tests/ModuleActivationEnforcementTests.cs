using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Modules;
using Bazaar.Install;
using Bazaar.Install.Abstractions;
using Bazaar.Install.Trust;
using Bazaar.ModulePermissions;
using Bazaar.ModulePermissions.Fs;
using Bazaar.ModulePermissions.Http;
using Bazaar.ModulePermissions.Process;
using Bazaar.ModulePermissions.Secrets;
using Bazaar.Secrets;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.ModuleHost;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 48 section 1 through the activation path: a packaged, signed and owner-approved test module is started by
/// <see cref="ModuleActivationHost"/> as the host composes it, receives its guarded host services from it, and uses its declared
/// file root, host, secret, program and data component, while every undeclared access is refused and audited.
/// </summary>
public sealed class ModuleActivationEnforcementTests : IDisposable
{
    private const string _module = "test.activated";
    private const string _publisher = "publisher-1";
    private static readonly string[] _declared = ["fs:local/*", "network:127.0.0.1", "secret:test/*", "process:tools/self", "data.read:kanban"];
    private static readonly string[] _adapters =
    [
        "module-permissions-fs", "module-permissions-http", "module-permissions-secrets",
        "module-permissions-process", "module-permissions-host-services",
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-modact-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_started_module_gets_guarded_services_and_is_held_to_what_it_declared()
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
            _ = await stream.ReadAsync(new byte[4096], ct);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"), ct);
        }, ct);

        Directory.CreateDirectory(Path.Combine(_root, "local"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{ModuleFsComponent.RootsSection}:local"] = Path.Combine(_root, "local"),
            [$"{ModuleProcessComponent.ProgramsSection}:tools/self:Executable"] = Environment.ProcessPath!,
            [$"{ModuleProcessComponent.ProgramsSection}:tools/self:WorkingDirectory"] = _root,
        }).Build();

        var manifest = new ComponentManifest(_module, "1.0.0", ComponentKind.Feature, [], []);
        var form = ModuleApprovalForm.Build(_module, "1.0.0", _publisher, _declared);
        var approval = new ModulePermissionApprovalRecord(_module, "1.0.0", _declared, Convert.ToHexStringLower(SHA256.HashData(form)), "owner-key", [1], "owner", DateTimeOffset.UnixEpoch);
        var package = new ModulePackage(_module, "1.0.0", _publisher, new HashSet<string>(_declared, StringComparer.Ordinal), new string('a', 64), "key-1",
            new HostRequirements(1, ["linux"], ["x64"], []), [1]);

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddSingleton<IModulePermissionDenialSink>(sink);
        services.AddSingleton<ISecretStore>(store);
        services.AddSingleton<IModuleHealth>(new ManifestModuleHealth(manifest));
        services.AddSingleton<IModuleDataSource>(new KanbanSource());
        services.AddSingleton<IModuleInstallStore>(new Approvals(approval));
        services.AddSingleton<IModuleSignatureVerifier>(new AlwaysValid());
        services.AddSingleton<IOwnerApprovalVerifier>(new OwnerAccepts());
        services.AddSingleton<IModulePackageSource>(new OnePackage(package));
        services.AddBazaarModulePermissions();
        foreach (var component in HostComponents.All.Where(c => _adapters.Contains(c.Manifest.Id)))
        {
            component.AddServices(services, config);
        }

        services.AddBazaarModuleHost([manifest]);
        await using var provider = services.BuildServiceProvider();
        var host = provider.GetRequiredService<ModuleActivationHost>();

        Assert.Null(host.HostServicesOf(_module));
        var state = Assert.Single(await host.ActivateAllAsync(ct));
        Assert.Equal(ModuleActivationStatus.Active, state.Status);
        var granted = host.HostServicesOf(_module);
        Assert.NotNull(granted);
        Assert.Equal(_module, granted.ModuleId);

        // _declared accesses work.
        var fs = provider.GetRequiredService<ModuleFileSystemFactory>().CreateFor(_module);
        await fs.WriteAllBytesAsync("local/a.txt", "hi"u8.ToArray(), ct);
        Assert.Equal("hi"u8.ToArray(), await fs.ReadAllBytesAsync("local/a.txt", ct));
        using var http = new HttpClient(provider.GetRequiredService<ModuleHttpHandlerFactory>().CreateHandlerFor(_module), disposeHandler: true);
        Assert.Equal("ok", await http.GetStringAsync($"http://127.0.0.1:{port}/", ct));
        using (await provider.GetRequiredService<ModuleSecretReaderFactory>().CreateFor(_module).ReadAsync("test/key", ct))
        {
        }

        var runner = provider.GetRequiredService<ModuleProcessRunnerFactory>().CreateFor(_module);
        Assert.False((await runner.RunAsync("tools/self", ["--version"], null, ct)).TimedOut);
        var page = await granted.Data.ReadAsync(new ModuleDataReadRequest("kanban", "cards"), ct);
        Assert.Single(page.Items);

        // Undeclared accesses are refused through the same activation, and each is audited.
        var before = sink.Count;
        Assert.ThrowsAny<Exception>(() => fs.Exists("cache/a.txt"));
        await Assert.ThrowsAnyAsync<Exception>(() => http.GetStringAsync("http://example.invalid/", ct));
        await Assert.ThrowsAnyAsync<Exception>(() => provider.GetRequiredService<ModuleSecretReaderFactory>().CreateFor(_module).ReadAsync("other/key", ct));
        await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync("tools/other", [], null, ct));
        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () => await granted.Data.WriteAsync(new ModuleDataWriteRequest("kanban", "cards", "1", default), ct));
        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () => await granted.Gc.PostAsync(new ModuleGcPost(Guid.NewGuid(), "m1", "hello"), ct));
        Assert.Equal(1, store.Reads);
        Assert.True(sink.Count - before >= 6, $"expected an audited denial per refusal, saw {sink.Count - before}");

        // Stopping the module takes its services and its set away: the same handles are refused afterwards.
        await host.DeactivateAsync(_module, ModuleDeactivationReason.HostStopping, ct);
        Assert.Null(host.HostServicesOf(_module));
        await Assert.ThrowsAsync<ModulePermissionDeniedException>(async () => await granted.Data.ReadAsync(new ModuleDataReadRequest("kanban", "cards"), ct));
    }

    private sealed class KanbanSource : IModuleDataSource
    {
        public string Component => "kanban";

        public bool SupportsWrite => false;

        public ValueTask<ModuleDataPage> ReadAsync(ModuleDataReadRequest request, CancellationToken ct = default) =>
            ValueTask.FromResult(new ModuleDataPage([JsonElement.Parse("{\"id\":1}")], null));

        public ValueTask<ModuleDataWriteResult> WriteAsync(ModuleDataWriteRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Approvals(params ModulePermissionApprovalRecord[] rows) : IModuleInstallStore
    {
        public Task RecordInstalledAsync(InstallAuditEntry entry, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RecordPermissionApprovalAsync(ModulePermissionApprovalRecord record, InstallAuditEntry entry, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ModulePermissionApprovalRecord>> ListPermissionApprovalsAsync(string moduleId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModulePermissionApprovalRecord>>(rows.Where(r => r.ModuleId == moduleId).ToList());
    }

    private sealed class AlwaysValid : IModuleSignatureVerifier
    {
        public ModuleSignatureStatus Verify(ModulePackage package) => ModuleSignatureStatus.Valid;
    }

    private sealed class OwnerAccepts : IOwnerApprovalVerifier
    {
        public bool Verify(ReadOnlySpan<byte> approvalForm, OwnerApprovalSignature signature) => true;
    }

    private sealed class OnePackage(ModulePackage package) : IModulePackageSource
    {
        public ValueTask<ModulePackage?> FindAsync(string moduleId, CancellationToken ct = default) =>
            ValueTask.FromResult<ModulePackage?>(moduleId == package.ModuleId ? package : null);
    }

    private sealed class Sink : IModulePermissionDenialSink
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Record(ModulePermissionDenial denial) => Interlocked.Increment(ref _count);
    }

    private sealed class CountingStore : ISecretStore
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult(new SecretValue("s3cret"u8));
        }

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
    }
}
