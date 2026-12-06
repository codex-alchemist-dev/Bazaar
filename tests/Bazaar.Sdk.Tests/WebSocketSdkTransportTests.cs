using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Sdk.Transport;

namespace Bazaar.Sdk.Tests;

public sealed class WebSocketSdkTransportTests
{
    [Fact]
    public async Task RealWebSocket_HandshakeAndOneRequest_RoundTrip()
    {
        int port = FreeLocalPort();
        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
        }
        catch (Exception ex) when (ex is HttpListenerException or PlatformNotSupportedException or NotSupportedException)
        {
            listener.Close();
            return; // HttpListener cannot start here; the in-memory tests cover the client.
        }

        var principal = Guid.NewGuid();
        var gcId = Guid.NewGuid();
        var codec = new JsonWireCodec();
        Task server = Task.Run(async () =>
        {
            try
            {
                HttpListenerContext context = await listener.GetContextAsync().WaitAsync(TestContext.Current.CancellationToken);
                WebSocket socket = (await context.AcceptWebSocketAsync(subProtocol: null)).WebSocket;

                Envelope hello = codec.Decode(await ReceiveTextAsync(socket, TestContext.Current.CancellationToken));
                Assert.Equal(WireTypes.Hello, hello.T);
                await SendAsync(socket, codec, new Envelope(WireProtocol.Major, WireTypes.Welcome, EnvelopeKind.Response, null, hello.Id, null, null, null,
                    codec.EncodePayload(FakeServer.BuildWelcome(principal))), TestContext.Current.CancellationToken);

                Envelope request = codec.Decode(await ReceiveTextAsync(socket, TestContext.Current.CancellationToken));
                Assert.Equal(WireTypes.GcList, request.T);
                var reply = new GcListReply([new GcListItem(gcId, "General", "gc", 2, 5, null)], HasMore: false, DefaultGcId: gcId);
                await SendAsync(socket, codec, new Envelope(WireProtocol.Major, WireTypes.GcList, EnvelopeKind.Response, null, request.Id, null, null, null,
                    codec.EncodePayload(reply)), TestContext.Current.CancellationToken);

                // Wait for the client to close, then answer its close. The client's dispose may drop the TCP connection
                // without a close frame (see the report on this test); the round trip above is what this test asserts.
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        WebSocketReceiveResult result = await socket.ReceiveAsync(new byte[1024], TestContext.Current.CancellationToken);
                        if (result.MessageType == WebSocketMessageType.Close) break;
                    }

                    if (socket.State is WebSocketState.CloseReceived or WebSocketState.Open)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, TestContext.Current.CancellationToken);
                    }
                }
                catch (WebSocketException)
                {
                    // The client dropped the socket without completing the close handshake.
                }
            }
            finally
            {
                listener.Close();
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            var transport = new WebSocketSdkTransport(new Uri($"ws://localhost:{port}/"));
            await using var client = await BazaarClient.ConnectAsync(transport, TestSupport.Options(), TestContext.Current.CancellationToken);

            Assert.Equal(principal, client.PrincipalId);
            GcListReply reply = await client.ListGcsAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(gcId, Assert.Single(reply.Items).GcId);
        }
        finally
        {
            await server.WaitAsync(TestSupport.Bound, TestContext.Current.CancellationToken);
        }
    }

    private static int FreeLocalPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<byte[]> ReceiveTextAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return message.ToArray();
    }

    private static ValueTask SendAsync(WebSocket socket, JsonWireCodec codec, Envelope envelope, CancellationToken cancellationToken)
    {
        var writer = new System.Buffers.ArrayBufferWriter<byte>();
        codec.Encode(envelope, writer);
        return socket.SendAsync(writer.WrittenMemory, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
    }
}
