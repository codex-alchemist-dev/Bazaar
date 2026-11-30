using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Transport.Grpc;
using Bazaar.Client.Transport.QuicNative;
using Bazaar.CompanyIdentity;
using Bazaar.Wire.Codec.Cbor;
using Bazaar.Wire.Codec.MemoryPack;
using Bazaar.Wire.Codec.MessagePack;
using Bazaar.Wire.Codec.Protobuf;

namespace Bazaar.Client.Wire.Transports;

/// <summary>
/// Builds the <see cref="WireClientTransportSet"/> a head installs: the gRPC and (where the platform has MsQuic) native QUIC connectors,
/// and every optional codec (doc 90 section 2). The connectors check the server's key-hash pin the same way <c>ws</c> does. A server
/// that offers none of them is reached over the floor (<c>ws</c> and JSON); one that offers them is reached over the best of them.
/// </summary>
public static class ClientWireTransports
{
    /// <summary>The set for <paramref name="endpoint"/>.</summary>
    /// <param name="endpoint">The server; its credential and pin go to the connectors.</param>
    /// <param name="deviceId">The device id sent as gRPC metadata.</param>
    /// <param name="includeQuic">False on a platform that cannot run native QUIC (Android).</param>
    public static WireClientTransportSet For(ServerEndpoint endpoint, string deviceId, bool includeQuic = true)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        var connectors = new List<Bazaar.Wire.Abstractions.IWireTransportConnector>
        {
            new GrpcWireConnector(new GrpcConnectorOptions
            {
                CredentialProvider = _ => ValueTask.FromResult(endpoint.Credential),
                DeviceId = deviceId,
                HttpHandlerFactory = endpoint.CreateHandler,
            }),
        };
        if (includeQuic)
        {
            var pin = endpoint.KeyHashPin;
            connectors.Insert(0, new QuicWireConnector(new QuicWireConnectorOptions
            {
                PinCertificate = pin is null ? null : certificate => ServerPin.Matches(certificate, pin),
            }));
        }

        return new WireClientTransportSet(connectors, [new CborWireCodec(), new MsgPackWireCodec(), new MemoryPackWireCodec(), new ProtobufWireCodec()]);
    }
}
