// Tests pass no CancellationToken to fake-clock and loopback calls; the harness applies its own timeouts.
#pragma warning disable xUnit1051
using Bazaar.Contracts.Wire;
using Bazaar.Server.Tests.Wire.Harness;
using Bazaar.Server.Wire.Connection;
using Cdax.Testing;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Tests.Wire;

/// <summary>Idempotent request layer (W6): unit tests on the executor, then end to end over a socket.</summary>
public sealed class IdempotencyTests
{
    private static readonly Guid _alice = Guid.NewGuid();

    private static IdempotentRequestExecutor Executor(FakeClock clock, int retentionH = 24) =>
        new(Options.Create(new WireOptions { RequestIdRetentionH = retentionH }), clock);

    [Fact]
    public async Task The_remembered_replies_stay_under_the_byte_cap_and_the_oldest_go_first()
    {
        var executor = new IdempotentRequestExecutor(Options.Create(new WireOptions { IdempotencyCacheMaxMib = 1 }), new FakeClock());
        var big = new byte[64 * 1024];

        // 10x the cap: 640 KiB x 16 = 10 MiB of distinct replies.
        for (var i = 0; i < 160; i++)
            await executor.ExecuteAsync(_alice, "d", "id" + i, _ => ValueTask.FromResult(WireReply.Ok(big)), default);

        Assert.True(executor.Bytes <= 1024 * 1024, $"Held {executor.Bytes} bytes.");
        Assert.True(executor.Evicted > 100);
        var runs = 0;
        await executor.ExecuteAsync(_alice, "d", "id159", _ => { runs++; return ValueTask.FromResult(WireReply.Ok(big)); }, default);
        Assert.Equal(0, runs); // The newest is still remembered.
    }

    [Fact]
    public async Task Same_device_and_id_runs_the_handler_once()
    {
        var executor = Executor(new FakeClock());
        var runs = 0;
        ValueTask<WireReply> Run(CancellationToken _) => ValueTask.FromResult(WireReply.Ok(new byte[] { (byte)Interlocked.Increment(ref runs) }));

        var first = await executor.ExecuteAsync(_alice, "d", "id1", Run, default);
        var second = await executor.ExecuteAsync(_alice, "d", "id1", Run, default);

        Assert.Equal(1, runs);
        Assert.Equal(first.Payload.ToArray(), second.Payload.ToArray());
    }

    [Fact]
    public async Task Ids_are_scoped_to_the_device()
    {
        var executor = Executor(new FakeClock());
        var runs = 0;
        ValueTask<WireReply> Run(CancellationToken _)
        {
            runs++;
            return ValueTask.FromResult(WireReply.Ok());
        }

        await executor.ExecuteAsync(_alice, "a", "id", Run, default);
        await executor.ExecuteAsync(_alice, "b", "id", Run, default);

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_retry_while_the_first_is_running_shares_its_result()
    {
        var executor = Executor(new FakeClock());
        var gate = new TaskCompletionSource();
        var runs = 0;
        async ValueTask<WireReply> Run(CancellationToken _)
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
            return WireReply.Ok(new byte[] { 9 });
        }

        var first = executor.ExecuteAsync(_alice, "d", "id", Run, default).AsTask();
        var second = executor.ExecuteAsync(_alice, "d", "id", Run, default).AsTask();
        gate.SetResult();
        var replies = await Task.WhenAll(first, second);

        Assert.Equal(1, runs);
        Assert.All(replies, r => Assert.Equal(new byte[] { 9 }, r.Payload.ToArray()));
    }

    [Fact]
    public async Task Stored_errors_are_replayed_but_internal_faults_may_be_retried()
    {
        var executor = Executor(new FakeClock());
        var runs = 0;
        ValueTask<WireReply> Denied(CancellationToken _)
        {
            runs++;
            return ValueTask.FromResult(WireReply.Fail(WireErrorCodes.NotFound));
        }

        ValueTask<WireReply> Fault(CancellationToken _)
        {
            runs++;
            return ValueTask.FromResult(WireReply.Fail(WireErrorCodes.Internal));
        }

        await executor.ExecuteAsync(_alice, "d", "denied", Denied, default);
        await executor.ExecuteAsync(_alice, "d", "denied", Denied, default);
        await executor.ExecuteAsync(_alice, "d", "fault", Fault, default);
        await executor.ExecuteAsync(_alice, "d", "fault", Fault, default);

        Assert.Equal(3, runs);
    }

    [Fact]
    public async Task A_cancelled_first_attempt_is_forgotten_so_a_retry_runs_again()
    {
        var executor = Executor(new FakeClock());
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var first = executor.ExecuteAsync(_alice, "d", "id", async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return WireReply.Ok();
        }, cts.Token).AsTask();
        await started.Task;
        var retry = executor.ExecuteAsync(_alice, "d", "id", _ => ValueTask.FromResult(WireReply.Ok(new byte[] { 5 })), default).AsTask();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(new byte[] { 5 }, (await retry).Payload.ToArray());
    }

    [Fact]
    public async Task Ids_expire_after_the_retention_window()
    {
        var clock = new FakeClock();
        var executor = Executor(clock);
        var runs = 0;
        ValueTask<WireReply> Run(CancellationToken _)
        {
            runs++;
            return ValueTask.FromResult(WireReply.Ok());
        }

        await executor.ExecuteAsync(_alice, "d", "id", Run, default);
        clock.Advance(TimeSpan.FromHours(23));
        await executor.ExecuteAsync(_alice, "d", "id", Run, default);
        Assert.Equal(1, runs);

        clock.Advance(TimeSpan.FromHours(2));
        await executor.ExecuteAsync(_alice, "d", "other", Run, default);
        await executor.ExecuteAsync(_alice, "d", "id", Run, default);

        Assert.Equal(3, runs);
        Assert.Equal(2, executor.Count);
    }

    [Fact]
    public async Task A_retried_gc_send_over_a_new_socket_returns_the_original_result_and_runs_once()
    {
        var posted = 0;
        var send = new DelegateHandler(WireTypes.GcSend, (c, _) =>
            ValueTask.FromResult(WireReply.Ok(c.Connection.Codec, new Pong($"n{Interlocked.Increment(ref posted)}"))));
        await using var server = await WireTestServer.StartAsync(handlers: [send]);

        await using var first = await WireTestClient.ConnectedAsync(server);
        var request = first.RequestOf(WireTypes.GcSend, new Ping(null), id: "send-1");
        await first.SendAsync(request);
        var original = first.Codec.DecodePayload<Pong>(await first.ReceiveAsync());

        // The link drops; the client reconnects as the same device and retries the same id.
        await using var second = await WireTestClient.ConnectedAsync(server);
        await second.SendAsync(request);
        var retried = second.Codec.DecodePayload<Pong>(await second.ReceiveAsync());

        Assert.Equal("n1", original.Nonce);
        Assert.Equal(original, retried);
        Assert.Equal(1, posted);
    }

    [Fact]
    public async Task Same_principal_device_and_id_returns_the_cached_reply_after_a_reconnect()
    {
        var posted = 0;
        var send = new DelegateHandler(WireTypes.GcSend, (c, _) =>
            ValueTask.FromResult(WireReply.Ok(c.Connection.Codec, new Pong($"{c.Connection.Principal.Id:N}-{Interlocked.Increment(ref posted)}"))));
        var auth = new FakeAuthenticator().Allow("alice", new PrincipalRef(Guid.NewGuid(), "human"));
        await using var server = await WireTestServer.StartAsync(auth: auth, handlers: [send]);

        await using var first = await WireTestClient.ConnectedAsync(server, "device-1", "alice");
        var request = first.RequestOf(WireTypes.GcSend, new Ping(null), id: "same-id");
        await first.SendAsync(request);
        var original = first.Codec.DecodePayload<Pong>(await first.ReceiveAsync());

        await using var second = await WireTestClient.ConnectedAsync(server, "device-1", "alice");
        await second.SendAsync(request);
        var retried = second.Codec.DecodePayload<Pong>(await second.ReceiveAsync());

        Assert.Equal(original, retried);
        Assert.Equal(1, posted);
    }

    // The device id comes from the client's hello, so a second principal can claim the first one's device id.
    // The request-id table must not hand it the first principal's cached reply, and its socket must not push the first one off.
    [Fact]
    public async Task Another_principal_on_the_same_device_id_and_request_id_does_not_get_the_first_principals_reply()
    {
        var posted = 0;
        var send = new DelegateHandler(WireTypes.GcSend, (c, _) =>
            ValueTask.FromResult(WireReply.Ok(c.Connection.Codec, new Pong($"{c.Connection.Principal.Id:N}-{Interlocked.Increment(ref posted)}"))));
        var auth = new FakeAuthenticator()
            .Allow("alice", new PrincipalRef(Guid.NewGuid(), "human"))
            .Allow("bob", new PrincipalRef(Guid.NewGuid(), "human"));
        await using var server = await WireTestServer.StartAsync(o => o.MaxSocketsPerDevice = 1, auth, [send]);

        await using var alice = await WireTestClient.ConnectedAsync(server, "shared-device", "alice");
        var request = alice.RequestOf(WireTypes.GcSend, new Ping(null), id: "same-id");
        await alice.SendAsync(request);
        var aliceReply = alice.Codec.DecodePayload<Pong>(await alice.ReceiveAsync());

        await using var bob = await WireTestClient.ConnectedAsync(server, "shared-device", "bob");
        await bob.SendAsync(request);
        var bobReply = bob.Codec.DecodePayload<Pong>(await bob.ReceiveAsync());

        Assert.NotEqual(aliceReply, bobReply);
        Assert.Equal(2, posted);

        // Claiming the device id must not push the first principal's socket off either.
        await alice.SendAsync(alice.RequestOf(WireTypes.GcSend, new Ping(null), id: "next-id"));
        var third = alice.Codec.DecodePayload<Pong>(await alice.ReceiveAsync());
        Assert.StartsWith(aliceReply.Nonce![..32], third.Nonce);
    }
}
