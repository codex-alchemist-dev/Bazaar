using System.Buffers;
using System.Net.WebSockets;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Wire.Abstractions;

namespace Bazaar.Server.Transport.WebSocket;

/// <summary>
/// One accepted WebSocket as a wire connection (doc 90 sections 1 and 2). Frames are whole messages; the text or binary message
/// type follows the codec (<see cref="BinaryFrames"/>). Behaviour is the former in-process socket handling of the connection
/// layer, unchanged.
/// </summary>
public sealed class WebSocketWireConnection : IFramedWireConnection
{
    private readonly System.Net.WebSockets.WebSocket _socket;

    /// <summary>Wraps <paramref name="socket"/>; <paramref name="profile"/> names the codec chosen in the upgrade (floor codec when none).</summary>
    public WebSocketWireConnection(System.Net.WebSockets.WebSocket socket, WireProfile profile, bool codecChosenAtConnect)
    {
        ArgumentNullException.ThrowIfNull(socket);
        _socket = socket;
        Profile = profile;
        CodecChosenAtConnect = codecChosenAtConnect;
    }

    /// <inheritdoc />
    public WireProfile Profile { get; }

    /// <inheritdoc />
    public bool BinaryFrames { get; set; }

    /// <inheritdoc />
    public int MaxFrameBytes { get; set; } = 256 * 1024;

    /// <inheritdoc />
    public bool CodecChosenAtConnect { get; }

    /// <inheritdoc />
    public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        await _socket.SendAsync(
            frame,
            BinaryFrames ? WebSocketMessageType.Binary : WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken)
    {
        var writer = new ArrayBufferWriter<byte>();
        while (true)
        {
            var result = await _socket.ReceiveAsync(writer.GetMemory(4096), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return WireReceive.Closed(_socket.CloseStatus is { } status ? (int)status : 0);
            }

            if (result.MessageType == WebSocketMessageType.Binary != BinaryFrames)
            {
                throw new WireFormatException("Frame type does not match the codec.");
            }

            writer.Advance(result.Count);
            if (writer.WrittenCount > MaxFrameBytes) throw new WireFormatException("Frame is too large.");
            if (result.EndOfMessage) return WireReceive.Data(writer.WrittenMemory.ToArray());
        }
    }

    /// <inheritdoc />
    public ValueTask CloseAsync(int code, CancellationToken cancellationToken) => CloseAsync(code, "closed", cancellationToken);

    /// <inheritdoc />
    public async ValueTask CloseAsync(int code, string reason, CancellationToken cancellationToken)
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        await _socket.CloseOutputAsync((WebSocketCloseStatus)code, reason, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
