using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Tests;

public sealed class BazaarClientLifecycleTests
{
    [Fact]
    public async Task ServerClose_EndsEvents_SetsCloseCode_CompletesCompletion_AndFailsInFlightRequest()
    {
        await using var server = new FakeServer();
        server.NoAnswer(WireTypes.GcList);
        await using var client = await TestSupport.ConnectAsync(server);

        Task<GcListReply> pending = client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken);
        await server.NextRequestAsync();
        server.CloseConnection(WireCloseCodes.Revoked);

        var ex = await Assert.ThrowsAsync<BazaarConnectionException>(() => pending).WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
        Assert.Equal(WireCloseCodes.Revoked, ex.CloseCode);

        await client.Completion.WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
        Assert.Equal(WireCloseCodes.Revoked, client.CloseCode);

        await using var events = client.Events.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.False(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BadFrameFromServer_EndsConnectionWithCode4400()
    {
        await using var server = new FakeServer();
        await using var client = await TestSupport.ConnectAsync(server);

        server.SendRawFrame("this is not an envelope");

        await client.Completion.WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
        Assert.Equal(WireCloseCodes.BadFrame, client.CloseCode);
        Assert.Equal(4400, client.CloseCode);

        await using var events = client.Events.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.False(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_AndLaterRequestsThrowObjectDisposed()
    {
        await using var server = new FakeServer();
        var client = await TestSupport.ConnectAsync(server);

        await client.DisposeAsync();
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken));
        await client.Completion.WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
    }
}
