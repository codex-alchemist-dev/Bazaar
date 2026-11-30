using System.Net.WebSockets;
using Bazaar.Client.Transport.WebSocket;
using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Abstractions.Wire;

/// <summary>
/// Opens <see cref="ClientWebSocket"/> connections to the server (docs/design/02-wire-protocol-and-sync.md). The socket handling lives in
/// <c>Bazaar.Client.Transport.WebSocket</c> (doc 90 section 2); this is the single-endpoint, floor-codec entry point the heads use.
/// Each connect creates a new socket; <c>configure</c> runs before the connect so callers can set the <c>Authorization</c> header.
/// Connect failures propagate as exceptions for the client to retry.
/// </summary>
public sealed class WebSocketWireTransportFactory : IWireTransportFactory
{
    private readonly Uri _endpoint;
    private readonly WebSocketWireConnector _connector;

    /// <summary>Creates a factory for one server endpoint.</summary>
    /// <param name="endpoint">The socket URL, such as <c>wss://host/ws</c>.</param>
    /// <param name="configure">Optional setup of the socket options (headers, proxy) before connecting.</param>
    /// <param name="maxFrameBytes">The largest message accepted; a larger one closes the socket with 4400.</param>
    /// <param name="binary">Sends messages as binary frames instead of text (the JSON codec is text).</param>
    public WebSocketWireTransportFactory(Uri endpoint, Action<ClientWebSocketOptions>? configure = null, int maxFrameBytes = 256 * 1024, bool binary = false)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFrameBytes);
        _endpoint = endpoint;
        _connector = new WebSocketWireConnector(new WebSocketConnectorOptions { Configure = configure, MaxFrameBytes = maxFrameBytes, IsBinary = _ => binary });
    }

    /// <inheritdoc />
    public async ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var offer = new TransportOffer(WireNames.WebSocket, _endpoint.ToString(), null, [WireNames.Json]);
        var connection = await _connector.ConnectAsync(offer, [WireNames.Json], cancellationToken).ConfigureAwait(false);
        return new ProfiledConnection(connection);
    }
}

/// <summary>Adapts a <c>Bazaar.Wire.Abstractions</c> connection to the client's connection type, keeping its transport and codec.</summary>
internal sealed class ProfiledConnection(Bazaar.Wire.Abstractions.IWireConnection inner) : IProfiledWireConnection
{
    public string Transport => inner.Profile.Transport;

    public string Codec => inner.Profile.Codec;

    public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => inner.SendAsync(frame, cancellationToken);

    public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken)
    {
        var received = await inner.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        return received.IsClosed ? WireReceive.Closed(received.CloseCode ?? 0) : WireReceive.Data(received.Frame);
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
