namespace Bazaar.Server.VmTransport.Tests.Adversarial;

/// <summary>Connections nobody expects or repeats, on the provider-neutral loopback listener. Provider ids are tested in each provider's own tests.</summary>
public class HostileListenerTests
{
    [Fact]
    public async Task A_connection_from_a_peer_nobody_waits_for_is_closed_at_once()
    {
        await using var listener = new LoopbackListener();
        var wait = listener.AcceptAsync("vm-a", CancellationToken.None).AsTask();

        var stranger = listener.Connect("vm-stranger");

        Assert.Equal(0, await stranger.FromHost.ReadAsync(new byte[1]).AsTask().WithinAsync());
        Assert.False(wait.IsCompleted);
    }

    [Fact]
    public async Task A_second_connection_from_the_same_peer_after_the_waiter_was_served_is_closed()
    {
        await using var listener = new LoopbackListener();
        var wait = listener.AcceptAsync("vm-a", CancellationToken.None);
        listener.Connect("vm-a");
        await using var first = await wait.AsTask().WithinAsync();

        var second = listener.Connect("vm-a");

        Assert.Equal(0, await second.FromHost.ReadAsync(new byte[1]).AsTask().WithinAsync());
        // The served connection is untouched by the intruder's close.
        Assert.True(first.Stream.CanRead);
    }

    [Fact]
    public async Task A_peer_is_never_handed_to_a_waiter_for_another_id()
    {
        await using var listener = new LoopbackListener();
        var waitA = listener.AcceptAsync("vm-a", CancellationToken.None).AsTask();
        var waitB = listener.AcceptAsync("vm-b", CancellationToken.None);

        listener.Connect("vm-b");
        await using var connection = await waitB.AsTask().WithinAsync();

        Assert.Equal("vm-b", connection.PeerVmId);
        await Task.Delay(100);
        Assert.False(waitA.IsCompleted);
    }
}
