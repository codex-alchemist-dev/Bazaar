using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Tests;

public sealed class BazaarClientRequestTests
{
    [Fact]
    public async Task ListGcsAsync_RoundTripsRequestAndReply()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.Respond<GcListRequest, GcListReply>(WireTypes.GcList, _ =>
            new GcListReply([new GcListItem(gcId, "General", "gc", 3, 12, null)], HasMore: false, DefaultGcId: gcId));
        await using var client = await TestSupport.ConnectAsync(server);

        GcListReply reply = await client.ListGcsAsync(limit: 7, includeThinking: true, TestContext.Current.CancellationToken);

        GcListItem item = Assert.Single(reply.Items);
        Assert.Equal(gcId, item.GcId);
        Assert.Equal(12, item.HeadSeq);
        Assert.Equal(gcId, reply.DefaultGcId);

        Envelope request = await server.NextRequestAsync();
        Assert.Equal(WireTypes.GcList, request.T);
        GcListRequest body = server.Decode<GcListRequest>(request);
        Assert.Equal(7, body.Limit);
        Assert.True(body.IncludeThinking);
    }

    [Fact]
    public async Task SendMessageAsync_RoundTrips_WithGcStreamAndRequestId()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.Respond<GcSend, GcSendResult>(WireTypes.GcSend, _ => new GcSendResult(41, 1));
        await using var client = await TestSupport.ConnectAsync(server);

        GcSendResult result = await client.SendMessageAsync(gcId, "hello there", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(41, result.N);
        Assert.Equal(1, result.Ev);

        Envelope request = await server.NextRequestAsync();
        Assert.Equal(WireTypes.GcSend, request.T);
        Assert.Equal(WireStreams.Gc(gcId), request.S);
        Assert.False(string.IsNullOrEmpty(request.Id));
        Assert.Equal("hello there", server.Decode<GcSend>(request).Text);
    }

    [Fact]
    public async Task GetHistoryAsync_RoundTripsPageAndCursor()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.Respond<GcHistory, GcPage>(WireTypes.GcHistory, _ =>
            new GcPage([TestSupport.Message(gcId, 19, "older")], HasMore: true));
        await using var client = await TestSupport.ConnectAsync(server);

        GcPage page = await client.GetHistoryAsync(gcId, before: 20, limit: 10, TestContext.Current.CancellationToken);

        Assert.True(page.HasMore);
        Assert.Equal("older", Assert.Single(page.Items).Text);

        Envelope request = await server.NextRequestAsync();
        Assert.Equal(WireStreams.Gc(gcId), request.S);
        GcHistory body = server.Decode<GcHistory>(request);
        Assert.Equal(20, body.Before);
        Assert.Equal(10, body.Limit);
    }

    [Fact]
    public async Task MarkReadAsync_RoundTripsAcknowledgement()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.RespondEmpty(WireTypes.GcRead);
        await using var client = await TestSupport.ConnectAsync(server);

        await client.MarkReadAsync(gcId, 9, TestContext.Current.CancellationToken);

        Envelope request = await server.NextRequestAsync();
        Assert.Equal(WireTypes.GcRead, request.T);
        Assert.Equal(WireStreams.Gc(gcId), request.S);
        GcRead body = server.Decode<GcRead>(request);
        Assert.Equal(9, body.UpToN);
    }

    [Fact]
    public async Task SubscribeToGcAsync_RoundTripsWithCursor()
    {
        await using var server = new FakeServer();
        var gcId = Guid.NewGuid();
        server.Respond<Subscribe, SubscribeResult>(WireTypes.Subscribe, subscribe =>
            new SubscribeResult([new StreamResult(subscribe.Streams[0].S, SubscribeStatuses.Ok)]));
        await using var client = await TestSupport.ConnectAsync(server);

        SubscribeResult result = await client.SubscribeToGcAsync(gcId, after: 4, editAfter: 2, TestContext.Current.CancellationToken);

        Assert.Equal(SubscribeStatuses.Ok, Assert.Single(result.Results).Status);

        Envelope request = await server.NextRequestAsync();
        StreamCursor cursor = Assert.Single(server.Decode<Subscribe>(request).Streams);
        Assert.Equal(WireStreams.Gc(gcId), cursor.S);
        Assert.Equal(4, cursor.After);
        Assert.Equal(2, cursor.EditAfter);
    }

    [Fact]
    public async Task ErrorAnswer_ThrowsBazaarRequestExceptionWithWireErrorCode()
    {
        await using var server = new FakeServer();
        server.Fail(WireTypes.GcList, new WireError(WireErrorCodes.RateLimited, "Too many requests.", 1500));
        await using var client = await TestSupport.ConnectAsync(server);

        var ex = await Assert.ThrowsAsync<BazaarRequestException>(() => client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(WireErrorCodes.RateLimited, ex.Error.Code);
        Assert.Equal(1500, ex.Error.RetryAfterMs);
    }

    [Fact]
    public async Task UnansweredRequest_ThrowsTimeoutExceptionAfterRequestTimeout()
    {
        await using var server = new FakeServer();
        server.NoAnswer(WireTypes.GcList);
        await using var client = await TestSupport.ConnectAsync(server, TestSupport.Options(requestTimeout: TimeSpan.FromMilliseconds(200)));

        await Assert.ThrowsAsync<TimeoutException>(() => client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancelledToken_CancelsPendingRequest()
    {
        await using var server = new FakeServer();
        server.NoAnswer(WireTypes.GcList);
        await using var client = await TestSupport.ConnectAsync(server);
        using var cancel = new CancellationTokenSource();

        Task<GcListReply> pending = client.ListGcsAsync(cancellationToken: cancel.Token);
        await server.NextRequestAsync();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending).WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
    }
}
