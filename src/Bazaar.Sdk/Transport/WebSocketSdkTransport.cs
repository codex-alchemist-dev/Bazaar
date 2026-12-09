using System.Buffers;
using System.Net.WebSockets;
using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk.Transport;

/// <summary>Connects over a WebSocket (<c>ws://</c> or <c>wss://</c>) and sends text frames, which is what the JSON codec uses.</summary>
public sealed class WebSocketSdkTransport : ISdkTransport
{
    private readonly Uri _endpoint;
    private readonly Action<ClientWebSocketOptions>? _configure;
    private readonly int _maxFrameBytes;

    /// <param name="endpoint">The server's wire endpoint.</param>
    /// <param name="configure">Sets headers, proxies or certificates on the socket before it connects.</param>
    /// <param name="maxFrameBytes">Largest inbound frame. A bigger one closes the socket with 4400.</param>
    public WebSocketSdkTransport(Uri endpoint, Action<ClientWebSocketOptions>? configure = null, int maxFrameBytes = 256 * 1024)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        _endpoint = endpoint;
        _configure = configure;
        _maxFrameBytes = maxFrameBytes;
    }

    /// <inheritdoc />
    public async ValueTask<ISdkConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        try
        {
            _configure?.Invoke(socket.Options);
            await socket.ConnectAsync(_endpoint, cancellationToken).ConfigureAwait(false);
            return new WebSocketConnection(socket, _maxFrameBytes);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class WebSocketConnection(ClientWebSocket socket, int maxFrameBytes) : ISdkConnection
    {
        private const int _chunkBytes = 16 * 1024;
        private const int _noStatusReceived = 1005;
        private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(2);
        private readonly SemaphoreSlim _sendGate = new(1, 1);

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await socket.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }

        public async ValueTask<SdkReceive> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseSent)) return SdkReceive.Closed(CloseCode());

            var message = new ArrayBufferWriter<byte>();
            byte[] chunk = ArrayPool<byte>.Shared.Rent(_chunkBytes);
            try
            {
                while (true)
                {
                    ValueWebSocketReceiveResult result;
                    try
                    {
                        result = await socket.ReceiveAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException)
                    {
                        return SdkReceive.Closed(0); // dropped without a close frame
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseOutputAsync(socket.CloseStatus is { } s && (int)s != _noStatusReceived ? s : WebSocketCloseStatus.NormalClosure).ConfigureAwait(false);
                        return SdkReceive.Closed(CloseCode());
                    }

                    if (message.WrittenCount + result.Count > maxFrameBytes)
                    {
                        await CloseOutputAsync((WebSocketCloseStatus)WireCloseCodes.BadFrame).ConfigureAwait(false);
                        return SdkReceive.Closed(WireCloseCodes.BadFrame);
                    }

                    message.Write(chunk.AsSpan(0, result.Count));
                    if (result.EndOfMessage) return SdkReceive.Data(message.WrittenMemory);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(_closeTimeout);
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The peer is gone or slow; disposing is the cleanup that matters.
            }
            finally
            {
                socket.Dispose();
                _sendGate.Dispose();
            }
        }

        private int CloseCode()
        {
            int code = socket.CloseStatus is { } status ? (int)status : 0;
            return code == _noStatusReceived ? 0 : code;
        }

        private async Task CloseOutputAsync(WebSocketCloseStatus status)
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
            try
            {
                using var timeout = new CancellationTokenSource(_closeTimeout);
                await _sendGate.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    await socket.CloseOutputAsync(status, null, timeout.Token).ConfigureAwait(false);
                }
                finally
                {
                    _sendGate.Release();
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The peer is gone; the caller reports the close either way.
            }
        }
    }
}
