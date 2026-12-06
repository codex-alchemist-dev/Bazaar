using Bazaar.Contracts.Wire.Codec;
using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Abstractions.Wire;

/// <summary>
/// The optional transport and codec modules a client head has installed (doc 90 section 2). Each head lists the modules it ships, such as
/// <c>grpc</c> or <c>quic</c> connectors and the CBOR codec; a module that is missing only drops its own entries from negotiation. The
/// floor (<c>ws</c> and JSON) is always there.
/// </summary>
/// <param name="Connectors">Transport connectors besides <c>ws</c>, in the order they are tried for the same transport.</param>
/// <param name="Codecs">Codecs besides JSON.</param>
/// <param name="TransportOrder"><c>wire.client.transport_order</c>; null uses the default.</param>
public sealed record WireClientTransportSet(
    IReadOnlyList<IWireTransportConnector> Connectors,
    IReadOnlyList<IWireCodec> Codecs,
    IReadOnlyList<string>? TransportOrder = null)
{
    /// <summary>The floor only: WebSocket and JSON.</summary>
    public static WireClientTransportSet Floor { get; } = new([], []);
}
