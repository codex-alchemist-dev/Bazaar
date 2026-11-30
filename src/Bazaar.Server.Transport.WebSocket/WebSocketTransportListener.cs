using Bazaar.Contracts.Wire.Codec;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Transport.WebSocket;

/// <summary>The <c>ws</c> entry that discovery and <c>welcome</c> advertise (doc 90 sections 4.3 and 6): the socket path on the address the client already uses.</summary>
public sealed class WebSocketTransportListener(IOptions<WebSocketTransportOptions> options, IEnumerable<IWireCodec> codecs) : IWireTransportListener
{
    /// <inheritdoc />
    public string Transport => WireNames.WebSocket;

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public IReadOnlyList<TransportOffer> Offers =>
        [new TransportOffer(Transport, options.Value.Path, WireNegotiator.SubprotocolPrefix.TrimEnd('.'), [.. codecs.Select(c => c.Name)])];
}
