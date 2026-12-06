using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Bazaar.Conduit.Relay;
using Xunit;

namespace Bazaar.Conduit.Tests.Relay;

/// <summary>The relay socket's inbound message cap, against a real loopback WebSocket server.</summary>
public sealed class ClientWebSocketRelaySocketTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Starts a one-shot server that sends the given text message to the first client, then waits.</summary>
    private static async Task<(HttpListener Listener, Uri Uri)> ServeAsync(string text, CancellationToken ct)
    {
        var port = FreePort();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync().WaitAsync(ct);
            var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { }, TaskScheduler.Default);
        }, ct);
        return (listener, new Uri($"ws://127.0.0.1:{port}/"));
    }

    [Fact]
    public async Task A_message_within_the_cap_is_received_whole()
    {
        var ct = TestContext.Current.CancellationToken;
        var (listener, uri) = await ServeAsync(new string('a', 200), ct);
        using var socket = new ClientWebSocketRelaySocket(maxMessageBytes: 256);
        try
        {
            await socket.ConnectAsync(uri, ct);

            var received = await socket.ReceiveAsync(ct);

            Assert.Equal(200, received!.Length);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task A_message_over_the_cap_is_refused_and_not_buffered()
    {
        var ct = TestContext.Current.CancellationToken;
        var (listener, uri) = await ServeAsync(new string('b', 300), ct);
        using var socket = new ClientWebSocketRelaySocket(maxMessageBytes: 256);
        try
        {
            await socket.ConnectAsync(uri, ct);

            await Assert.ThrowsAsync<InvalidDataException>(() => socket.ReceiveAsync(ct));
        }
        finally
        {
            listener.Stop();
        }
    }
}
