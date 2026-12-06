using System.Net;
using System.Net.Sockets;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.SleepWake.ActivationProxy.Tests;

/// <summary>The relay over real loopback sockets on ephemeral ports (doc 75 sections 5.4 and 9). Timeouts run on a fake clock.</summary>
public sealed class RelayActivationProviderTests : IAsyncDisposable
{
    private readonly FakeCoordinator _coordinator = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly TcpListener _target = new(IPAddress.Loopback, 0);
    private readonly List<Task> _echoes = [];
    private readonly RelayActivationProvider _relay;

    public RelayActivationProviderTests()
    {
        _target.Start();
        _echoes.Add(EchoLoop());
        _relay = new RelayActivationProvider(() => _coordinator, () => _coordinator, () => _coordinator, _clock, TimeSpan.FromSeconds(30));
    }

    private int TargetPort => ((IPEndPoint)_target.LocalEndpoint).Port;

    private ActivationSpec Spec(string id = "llama") => new(id, "127.0.0.1:0", $"127.0.0.1:{TargetPort}", "wake " + id);

    private async Task<TcpClient> ConnectAsync(string id = "llama")
    {
        var client = new TcpClient();
        await client.ConnectAsync(_relay.LocalEndpoint(id)!, TestContext.Current.CancellationToken);
        return client;
    }

    private async Task EchoLoop()
    {
        while (true)
        {
            TcpClient peer;
            try
            {
                peer = await _target.AcceptTcpClientAsync();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException or OperationCanceledException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (peer)
                {
                    var stream = peer.GetStream();
                    await stream.WriteAsync("hello from target\n"u8.ToArray());
                    var buffer = new byte[1024];
                    int n;
                    while ((n = await stream.ReadAsync(buffer)) > 0)
                    {
                        await stream.WriteAsync(buffer.AsMemory(0, n));
                    }
                }
            });
        }
    }

    private static async Task<string> ReadAsync(NetworkStream stream, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, count - read), TestContext.Current.CancellationToken);
            Assert.True(n > 0, "the connection closed early");
            read += n;
        }

        return System.Text.Encoding.UTF8.GetString(buffer);
    }

    [Fact]
    public async Task The_first_connection_wakes_the_service_and_bytes_flow_both_ways()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        using var client = await ConnectAsync();
        var stream = client.GetStream();

        Assert.Equal("hello from target\n", await ReadAsync(stream, "hello from target\n".Length)); // target to client
        await stream.WriteAsync("ping"u8.ToArray(), TestContext.Current.CancellationToken); // client to target and back
        Assert.Equal("ping", await ReadAsync(stream, 4));

        Assert.Equal(1, _coordinator.Wakes);
        Assert.Equal((WakeReason.Request, "service:activation-proxy"), (_coordinator.LastReason, _coordinator.LastActor));
    }

    [Fact]
    public async Task A_later_connection_while_the_service_runs_does_not_wake_it_again()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        using (var first = await ConnectAsync())
        {
            _ = await ReadAsync(first.GetStream(), 5);
        }

        using var second = await ConnectAsync();
        _ = await ReadAsync(second.GetStream(), 5);

        Assert.Equal(1, _coordinator.Wakes);
    }

    [Fact]
    public async Task A_service_that_never_sleeps_is_relayed_without_any_wake()
    {
        _coordinator.State = SleepState.NeverSleeps;
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);

        using var client = await ConnectAsync();
        _ = await ReadAsync(client.GetStream(), 5);

        Assert.Equal(0, _coordinator.Wakes);
    }

    [Fact]
    public async Task A_wake_that_does_not_finish_in_time_closes_the_connection_on_the_fake_clock()
    {
        _coordinator.WakeHangs = true;
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        using var client = await ConnectAsync();
        var read = client.GetStream().ReadAsync(new byte[16], TestContext.Current.CancellationToken).AsTask();

        for (var i = 0; i < 5000 && !read.IsCompleted; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        Assert.True(read.IsCompleted, "the held connection was never closed");
        Assert.Equal(0, await read); // closed, no bytes
        Assert.Equal(1, _coordinator.Wakes);
    }

    [Fact]
    public async Task A_wake_that_fails_closes_the_connection()
    {
        _coordinator.WakeThrows = true;
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        using var client = await ConnectAsync();

        var n = await client.GetStream().ReadAsync(new byte[16], TestContext.Current.CancellationToken);

        Assert.Equal(0, n);
    }

    [Theory]
    [InlineData("0.0.0.0:0")]
    [InlineData("192.0.2.10:8080")]
    [InlineData("10.1.2.3:80")]
    [InlineData("example.com:80")]
    [InlineData("[::]:0")]
    [InlineData("no-port")]
    [InlineData("127.0.0.1:99999")]
    public async Task A_listen_address_that_is_not_loopback_is_refused(string address)
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _relay.InstallAsync(new ActivationSpec("llama", address, "127.0.0.1:1", "wake"), TestContext.Current.CancellationToken));
        Assert.Null(_relay.LocalEndpoint("llama"));
    }

    [Fact]
    public async Task A_target_address_that_is_not_loopback_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _relay.InstallAsync(new ActivationSpec("llama", "127.0.0.1:0", "192.0.2.10:80", "wake"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("127.0.0.1:0")]
    [InlineData("localhost:0")]
    [InlineData("[::1]:0")]
    public async Task Loopback_names_are_accepted(string address)
    {
        if (address.StartsWith("[::1]", StringComparison.Ordinal) && !Socket.OSSupportsIPv6)
        {
            return;
        }

        await _relay.InstallAsync(new ActivationSpec("llama", address, $"127.0.0.1:{TargetPort}", "wake"), TestContext.Current.CancellationToken);

        Assert.True(IPAddress.IsLoopback(_relay.LocalEndpoint("llama")!.Address));
    }

    [Fact]
    public async Task Removing_the_service_releases_the_port_and_closes_open_connections()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        var port = _relay.LocalEndpoint("llama")!.Port;
        using var client = await ConnectAsync();
        _ = await ReadAsync(client.GetStream(), 5);

        await _relay.RemoveAsync("llama", TestContext.Current.CancellationToken);

        Assert.Equal(0, await ReadToEndAsync(client.GetStream()));
        using var rebound = new TcpListener(IPAddress.Loopback, port);
        rebound.Start(); // throws if the relay still holds the port
        Assert.Null(_relay.LocalEndpoint("llama"));
    }

    private static async Task<int> ReadToEndAsync(NetworkStream stream)
    {
        var buffer = new byte[256];
        int n;
        while ((n = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)) > 0)
        {
            // drain what the target still said
        }

        return n;
    }

    [Fact]
    public async Task Connections_count_as_activity_and_probes_do_not()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        _ = await _relay.ProbeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, _coordinator.Touches);

        using var client = await ConnectAsync();
        _ = await ReadAsync(client.GetStream(), 5);

        Assert.True(_coordinator.Touches >= 1);
        Assert.Equal(ActivityKind.Request, _coordinator.LastKind);
    }

    [Fact]
    public async Task The_probe_is_usable_while_listening_and_not_after_shutdown()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        var live = await _relay.ProbeAsync(TestContext.Current.CancellationToken);
        Assert.True(live.Usable);
        Assert.Contains("loopback", live.Features);

        await _relay.DisposeAsync();

        var dead = await _relay.ProbeAsync(TestContext.Current.CancellationToken);
        Assert.False(dead.Usable);
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Installing_a_service_again_replaces_its_listener()
    {
        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);
        var first = _relay.LocalEndpoint("llama")!.Port;

        await _relay.InstallAsync(Spec(), TestContext.Current.CancellationToken);

        Assert.NotNull(_relay.LocalEndpoint("llama"));
        _ = first;
        using var client = await ConnectAsync();
        _ = await ReadAsync(client.GetStream(), 5);
    }

    [Fact]
    public void The_manifest_declares_a_provider_that_is_off_by_default_and_needs_sleep_wake()
    {
        var m = ActivationProxyComponent.ManifestDefinition;

        Assert.Equal("sleep-wake-activation-proxy", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.Equal(["sleep-wake"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public async Task The_component_registers_the_relay_as_an_activation_provider_without_building_the_coordinator()
    {
        var services = new ServiceCollection();
        new ActivationProxyComponent().AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Bazaar:SleepWake:WakeTimeoutSeconds"] = "5" }).Build());
        await using var provider = services.BuildServiceProvider();

        var providers = provider.GetServices<IActivationProvider>().ToList();

        var relay = Assert.IsType<RelayActivationProvider>(Assert.Single(providers));
        Assert.Equal(ActivationMode.Relay, relay.Mode);
        Assert.Equal(TimeSpan.FromSeconds(5), ActivationProxyComponent.WakeTimeout(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Bazaar:SleepWake:WakeTimeoutSeconds"] = "5" }).Build()));
        Assert.Equal(TimeSpan.FromSeconds(30), ActivationProxyComponent.WakeTimeout(new ConfigurationBuilder().Build()));
    }

    [Fact]
    public async Task The_real_coordinator_and_the_relay_resolve_without_a_dependency_cycle()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        new Bazaar.Server.SleepWake.SleepWakeComponent().AddServices(services, configuration);
        new ActivationProxyComponent().AddServices(services, configuration);

        await using var sp = services.BuildServiceProvider();

        Assert.NotNull(sp.GetRequiredService<ISleepCoordinator>());
        Assert.NotNull(sp.GetRequiredService<IActivationProvider>());
    }

    public async ValueTask DisposeAsync()
    {
        await _relay.DisposeAsync();
        _target.Stop();
        await Task.WhenAll(_echoes);
    }
}

/// <summary>Stands in for the SleepWake coordinator: records wakes and touches and lets a test make a wake hang or fail.</summary>
internal sealed class FakeCoordinator : ISleepCoordinator, ISleepStateReader, IActivityReporter
{
    private int _wakes;
    private int _touches;

    public SleepState State { get; set; } = SleepState.Sleeping;

    public bool WakeHangs { get; set; }

    public bool WakeThrows { get; set; }

    public int Wakes => Volatile.Read(ref _wakes);

    public int Touches => Volatile.Read(ref _touches);

    public WakeReason LastReason { get; private set; }

    public string LastActor { get; private set; } = string.Empty;

    public ActivityKind LastKind { get; private set; }

    public async ValueTask EnsureAwakeAsync(string serviceId, WakeReason reason, Principal by, CancellationToken ct)
    {
        Interlocked.Increment(ref _wakes);
        LastReason = reason;
        LastActor = by.ToString();
        if (WakeThrows)
        {
            throw new WakeFailedException(serviceId, "no");
        }

        if (WakeHangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        State = SleepState.Running;
    }

    public ValueTask ForceWakeAsync(string serviceId, Principal by, string reason, CancellationToken ct) => ValueTask.CompletedTask;

    public ValueTask SleepNowAsync(string serviceId, Principal by, string reason, CancellationToken ct) => ValueTask.CompletedTask;

    public SleepStatus Status(string serviceId) => new(serviceId, SleepPolicy.IdleTimeout, State, null, null, 0);

    public IReadOnlyList<SleepStatus> All() => [];

    public void Touch(string serviceId, ActivityKind kind)
    {
        Interlocked.Increment(ref _touches);
        LastKind = kind;
    }
}
