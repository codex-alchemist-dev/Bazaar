using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Tests;

public sealed class BazaarClientEventTests
{
    private static readonly string[] _expectedTexts = ["first", "second", "third"];
    private static readonly long?[] _expectedSequences = [1, 2, 3];

    [Fact]
    public async Task ServerEvents_ArriveInOrder_AndGcMessageDecodes()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        await using var client = await TestSupport.ConnectAsync(server);

        server.PushEvent(WireTypes.GcMessage, TestSupport.Message(gcId, 1, "first"), WireStreams.Gc(gcId), 1);
        server.PushEvent(WireTypes.GcMessage, TestSupport.Message(gcId, 2, "second"), WireStreams.Gc(gcId), 2);
        server.PushEvent(WireTypes.GcMessage, TestSupport.Message(gcId, 3, "third"), WireStreams.Gc(gcId), 3);

        await using var events = client.Events.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        var texts = new List<string>();
        var sequences = new List<long?>();
        for (int i = 0; i < 3; i++)
        {
            Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
            BazaarEvent current = events.Current;
            Assert.Equal(WireTypes.GcMessage, current.Type);
            Assert.Equal(WireStreams.Gc(gcId), current.Stream);
            sequences.Add(current.Sequence);
            WireGcMessage message = TestSupport.Present(current.AsGcMessage());
            Assert.Equal(gcId, message.GcId);
            texts.Add(message.Text);
        }

        Assert.Equal(_expectedTexts, texts);
        Assert.Equal(_expectedSequences, sequences);
    }

    [Fact]
    public async Task PongEvents_AreNotSurfaced()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        await using var client = await TestSupport.ConnectAsync(server);

        server.PushEvent(WireTypes.Pong, new Pong("nonce-1"));
        server.PushEvent(WireTypes.GcMessage, TestSupport.Message(gcId, 1, "after pong"), WireStreams.Gc(gcId), 1);

        await using var events = client.Events.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
        Assert.Equal(WireTypes.GcMessage, events.Current.Type);
    }

    [Fact]
    public async Task UnknownEventType_IsSurfaced_AndClientKeepsWorking()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.Respond<GcListRequest, GcListReply>(WireTypes.GcList, _ => new GcListReply([], HasMore: false, DefaultGcId: null));
        await using var client = await TestSupport.ConnectAsync(server);

        server.PushRawEvent("future.widget", "{\"shape\":\"round\"}");
        server.PushEvent(WireTypes.GcMessage, TestSupport.Message(gcId, 1, "known"), WireStreams.Gc(gcId), 1);

        await using var events = client.Events.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
        Assert.Equal("future.widget", events.Current.Type);
        Assert.Null(events.Current.AsGcMessage());

        Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken));
        Assert.Equal("known", TestSupport.Present(events.Current.AsGcMessage()).Text);

        GcListReply reply = await client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(reply.Items);
        Assert.Null(client.CloseCode);
    }
}
