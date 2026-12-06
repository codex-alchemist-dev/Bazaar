using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using static Bazaar.Server.Tests.Gateway.Adapters.OpenAi.OpenAiChatTestRig;

namespace Bazaar.Server.Tests.Gateway.Adapters.OpenAi;

/// <summary>
/// A real socket, not a stub handler: the client timeout must cut off a body that stalls after its first chunk. A stub's
/// stream ignores the client timeout, so only a socket proves the stream reader's timeout path.
/// </summary>
public class OpenAiStalledStreamTests
{
    [Fact]
    public async Task A_stream_that_stalls_after_the_first_chunk_ends_as_a_timeout()
    {
        var ct = TestContext.Current.CancellationToken;
        var firstEvent = Fixture("text_stream.sse").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)[1] + "\n\n";
        var chunk = Encoding.UTF8.GetBytes(firstEvent);
        var head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n";
        var chunked = Encoding.UTF8.GetBytes(head + $"{chunk.Length:X}\r\n" + firstEvent + "\r\n");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            var stream = socket.GetStream();
            var discard = new byte[8192];
            await stream.ReadAtLeastAsync(discard, 1, throwOnEndOfStream: false, ct);
            await stream.WriteAsync(chunked, ct);
            await stream.FlushAsync(ct);
            await Task.Delay(Timeout.Infinite, ct);
        }, ct);

        using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(500) };
        var endpoint = new ProviderEndpoint($"http://127.0.0.1:{port}/v1", "requested-model", "test-placeholder-key");
        var adapter = new OpenAiChatAdapter(http, null);

        var events = await Collect(adapter.StreamAsync(endpoint, Request, ct));

        Assert.Equal("Hel", TextOf(events));
        var failure = Assert.IsType<ModelEvent.Failure>(events[^1]);
        Assert.Equal("timeout", failure.Code);
    }
}
