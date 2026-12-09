using Bazaar.Client.Abstractions.Services;
using Bazaar.Client.OfflineSync;
using Bazaar.Client.OfflineSync.Service;
using Bazaar.Client.Services;
using Bazaar.Distribution;

namespace Bazaar.Client.Services.Tests;

public sealed class ClientServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bazaar-client-services-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup of a temp folder.
        }
    }

    private ClientServiceContext Context(Func<Guid?> device, List<string>? log = null) =>
        new(
            () => new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1/") },
            () => "token",
            _ => Task.FromResult(device()),
            _dir,
            line => log?.Add(line),
            new ClientServiceRegistry());

    private sealed class Probe(string id, Func<ValueTask<IAsyncDisposable?>> start) : IClientServiceModule
    {
        public string Id => id;

        public int Starts { get; private set; }

        public ValueTask<IAsyncDisposable?> StartAsync(ClientServiceContext context, CancellationToken cancellationToken)
        {
            Starts++;
            return start();
        }
    }

    private sealed class Handle : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_module_that_cannot_start_is_offered_the_next_start_and_running_ones_are_left_alone()
    {
        var ready = false;
        var handle = new Handle();
        var late = new Probe("late", () => ValueTask.FromResult<IAsyncDisposable?>(ready ? handle : null));
        var early = new Probe("early", () => ValueTask.FromResult<IAsyncDisposable?>(new Handle()));
        await using var host = new ClientServiceHost([early, late]);
        var context = Context(() => null);

        await host.StartAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(["early"], host.Running);
        ready = true;
        await host.StartAsync(context, TestContext.Current.CancellationToken);

        Assert.Equal(["early", "late"], host.Running);
        Assert.Equal(1, early.Starts);
        Assert.Equal(2, late.Starts);
    }

    [Fact]
    public async Task A_throwing_module_is_logged_and_does_not_stop_the_others()
    {
        var log = new List<string>();
        var bad = new Probe("bad", () => throw new InvalidOperationException("boom"));
        var good = new Probe("good", () => ValueTask.FromResult<IAsyncDisposable?>(new Handle()));
        await using var host = new ClientServiceHost([bad, good]);

        await host.StartAsync(Context(() => null, log), TestContext.Current.CancellationToken);

        Assert.Equal(["good"], host.Running);
        Assert.Contains(log, l => l.Contains("bad", StringComparison.Ordinal) && l.Contains("boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Disposing_the_host_disposes_started_modules()
    {
        var handle = new Handle();
        var host = new ClientServiceHost([new Probe("a", () => ValueTask.FromResult<IAsyncDisposable?>(handle))]);
        await host.StartAsync(Context(() => null), TestContext.Current.CancellationToken);

        await host.DisposeAsync();

        Assert.True(handle.Disposed);
    }

    [Fact]
    public async Task Offline_sync_waits_for_a_device_id_then_publishes_its_client()
    {
        Guid? device = null;
        var context = Context(() => device);
        await using var host = new ClientServiceHost([new OfflineSyncServiceModule()]);

        await host.StartAsync(context, TestContext.Current.CancellationToken);
        Assert.Null(context.Services.Get<OfflineSyncClient>());
        device = Guid.NewGuid();
        await host.StartAsync(context, TestContext.Current.CancellationToken);

        var client = context.Services.Get<OfflineSyncClient>();
        Assert.NotNull(client);
        Assert.Equal(device, client.DeviceId);
        Assert.True(Directory.Exists(Path.Combine(_dir, "offline-sync", "queue")) || Directory.Exists(Path.Combine(_dir, "offline-sync")));
        await host.DisposeAsync();
        Assert.Null(context.Services.Get<OfflineSyncClient>());
    }

    [Fact]
    public async Task Composition_retries_until_the_device_signs_in()
    {
        Guid? device = null;
        var context = Context(() => device);
        var composition = new ClientServiceComposition([new OfflineSyncServiceModule()], context, TimeSpan.FromMilliseconds(20));

        var run = composition.RunAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Null(context.Services.Get<OfflineSyncClient>());
        device = Guid.NewGuid();
        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.NotNull(composition.Services.Get<OfflineSyncClient>());
        await composition.DisposeAsync();
    }

    [Fact]
    public void Manifest_roles_split_the_main_list_from_the_service_list()
    {
        var manifest = DistributionManifest.Parse("""
            { "program": "t", "entries": [
              { "type": "System.Object", "assembly": "System.Runtime" },
              { "type": "Bazaar.Client.OfflineSync.Service.OfflineSyncServiceModule", "assembly": "Bazaar.Client.OfflineSync.Service", "role": "service" } ] }
            """);

        var main = DistributionLoader.Load<object>(manifest);
        var services = DistributionLoader.LoadRole<IClientServiceModule>(manifest, "service");

        Assert.Single(main);
        Assert.IsType<OfflineSyncServiceModule>(Assert.Single(services).Instance);
    }
}
