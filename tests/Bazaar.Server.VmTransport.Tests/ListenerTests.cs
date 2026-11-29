using Bazaar.Contracts.Vms;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport.Tests;

/// <summary>Listener matching for the provider-neutral listener, driven by a loopback listener. The Hyper-V and vsock providers test their own listeners.</summary>
public class ListenerTests
{
    [Fact]
    public async Task Loopback_hands_a_connection_to_the_waiter_for_that_peer()
    {
        await using var listener = new LoopbackListener();
        var wait = listener.AcceptAsync("vm-a", CancellationToken.None);

        var end = listener.Connect("vm-a");
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.Equal("vm-a", connection.PeerVmId);
        Assert.Equal(GuestTransportKind.Loopback, connection.Kind);
        await end.ToHost.WriteAsync(new byte[] { 42 });
        var read = new byte[1];
        await connection.Stream.ReadExactlyAsync(read).AsTask().WithinAsync();
        Assert.Equal(42, read[0]);
    }

    [Fact]
    public async Task A_peer_nobody_waits_for_is_closed_and_the_right_peer_still_gets_through()
    {
        await using var listener = new LoopbackListener();
        var wait = listener.AcceptAsync("vm-a", CancellationToken.None);

        var intruder = listener.Connect("vm-b");
        var eof = await intruder.FromHost.ReadAsync(new byte[1]).AsTask().WithinAsync();
        var real = listener.Connect("vm-a");
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.Equal(0, eof);
        Assert.Equal("vm-a", connection.PeerVmId);
        Assert.NotNull(real);
    }

    [Fact]
    public async Task A_second_wait_for_the_same_vm_replaces_the_first()
    {
        await using var listener = new LoopbackListener();
        var first = listener.AcceptAsync("vm-a", CancellationToken.None).AsTask();
        var second = listener.AcceptAsync("vm-a", CancellationToken.None).AsTask();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WithinAsync());
        listener.Connect("vm-a");
        await using var connection = await second.WithinAsync();
        Assert.Equal("vm-a", connection.PeerVmId);
    }

    [Fact]
    public async Task A_cancelled_wait_stops_waiting_and_a_later_connection_is_refused()
    {
        await using var listener = new LoopbackListener();
        using var cts = new CancellationTokenSource();
        var wait = listener.AcceptAsync("vm-a", cts.Token).AsTask();

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WithinAsync());
        var late = listener.Connect("vm-a");

        Assert.Equal(0, await late.FromHost.ReadAsync(new byte[1]).AsTask().WithinAsync());
    }

    [Fact]
    public async Task Disposing_the_listener_cancels_waiters()
    {
        var listener = new LoopbackListener();
        var wait = listener.AcceptAsync("vm-a", CancellationToken.None).AsTask();

        await listener.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WithinAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => listener.AcceptAsync("vm-a", CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task A_factory_opens_a_channel_from_a_waiting_listener_and_checks_the_hello()
    {
        await using var listener = new LoopbackListener();
        var factory = new GuestChannelFactory(new GuestChannelOptions(), TimeProvider.System);
        var open = factory.OpenAsync(listener, "vm-a", new GuestHandshake("vm-x", "n-1"), CancellationToken.None);

        var end = listener.Connect("vm-a");
        await GuestFrameCodec.WriteAsync(end.ToHost, new Hello("v", "vm-x", "n-1"), CancellationToken.None);

        await using var channel = await open.WithinAsync();
        Assert.Equal(GuestChannelState.Open, channel.State);
    }

    [Fact]
    public void Registration_adds_the_factory_and_does_not_replace_a_listener_the_host_chose()
    {
        var chosen = new LoopbackListener();
        var services = new ServiceCollection();
        services.AddSingleton<IGuestConnectionListener>(chosen);

        services.AddBazaarVmTransport();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<GuestChannelFactory>());
        Assert.Same(chosen, provider.GetRequiredService<IGuestConnectionListener>());
        Assert.NotNull(provider.GetRequiredService<GuestChannelOptions>());
    }

    [Fact]
    public void Registration_registers_no_listener_so_no_provider_is_implied()
    {
        var services = new ServiceCollection();

        services.AddBazaarVmTransport();
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<IGuestConnectionListener>());
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IGuestConnectionListener));
    }

    [Fact]
    public void The_module_declares_windows_and_linux_hosts()
    {
        Assert.Equal(["windows", "linux"], VmTransportModule.Requirements.OperatingSystems);
        Assert.Empty(Contracts.Modules.HostCompatibility.ValidateRequirements(VmTransportModule.Requirements));
    }
}
