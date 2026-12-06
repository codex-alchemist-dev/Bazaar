using System.Net.WebSockets;
using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Transport.WebSocket;

/// <summary>
/// The <c>ws</c> connector (doc 90 sections 2 and 4.2). Naming only the floor codec sends no subprotocol (Mode B: <c>hello</c> picks, as
/// every older server expects); naming others sends <c>Sec-WebSocket-Protocol: bazaar.v1.&lt;codec&gt;, ...</c> in preference order (Mode A) and the
/// server's echo is the chosen codec.
/// </summary>
public sealed class WebSocketWireConnector(WebSocketConnectorOptions? options = null) : IWireTransportConnector
{
    private readonly WebSocketConnectorOptions _options = options ?? new WebSocketConnectorOptions();

    /// <inheritdoc />
    public string Transport => WireNames.WebSocket;

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public async ValueTask<IWireConnection> ConnectAsync(TransportOffer offer, IReadOnlyList<string> codecs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(codecs);
        if (codecs.Count == 0) throw new ArgumentException("At least one codec is required.", nameof(codecs));

        var named = !(codecs.Count == 1 && codecs[0] == WireNames.Json);
        var socket = new ClientWebSocket();
        try
        {
            _options.Configure?.Invoke(socket.Options);
            if (named)
            {
                foreach (var codec in codecs) socket.Options.AddSubProtocol(WireNegotiator.SubprotocolPrefix + codec);
            }

            await socket.ConnectAsync(Resolve(offer.Endpoint), cancellationToken).ConfigureAwait(false);
            var chosen = socket.SubProtocol is { } sub && sub.StartsWith(WireNegotiator.SubprotocolPrefix, StringComparison.Ordinal)
                ? sub[WireNegotiator.SubprotocolPrefix.Length..]
                : WireNames.Json;
            var type = _options.IsBinary(chosen) ? WebSocketMessageType.Binary : WebSocketMessageType.Text;
            return new WebSocketWireConnection(socket, new WireProfile(WireNames.WebSocket, chosen), _options.MaxFrameBytes, type);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private Uri Resolve(string endpoint)
    {
        var uri = Uri.TryCreate(endpoint, UriKind.Absolute, out var absolute) && absolute.Scheme is "ws" or "wss" or "http" or "https"
            ? absolute
            : new Uri(_options.BaseAddress ?? throw new InvalidOperationException("A relative ws offer needs a base address."), endpoint);
        var scheme = uri.Scheme switch { "http" => "ws", "https" => "wss", _ => uri.Scheme };
        return scheme == uri.Scheme ? uri : new UriBuilder(uri) { Scheme = scheme, Port = uri.IsDefaultPort ? -1 : uri.Port }.Uri;
    }
}
