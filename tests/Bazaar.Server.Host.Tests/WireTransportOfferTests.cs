using System.Buffers;
using System.Net.WebSockets;
using Bazaar.Client.Transport.Grpc;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Wire.Connection;
using Bazaar.Wire.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 90 sections 2 and 4: every installed transport and codec module is offered in <c>welcome</c>, and a client can run the wire
/// protocol over any of them. The server is the real wire components of <see cref="HostComponents"/> on an in-process test server.
/// </summary>
public sealed class WireTransportOfferTests : IAsyncLifetime
{
    private const string _credential = "good-credential";
    private static readonly string[] _allCodecs = ["json", "cbor", "msgpack", "memorypack", "protobuf"];
    private static readonly string[] _transports = ["grpc", "grpc-web", "ws"];
    private readonly Guid _principal = Guid.CreateVersion7();
    private WebApplication _app = null!;

    public async ValueTask InitializeAsync()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Wire:TransportsEnabled:0"] = "ws",
            ["Bazaar:Wire:TransportsEnabled:1"] = "grpc",
            ["Bazaar:Wire:TransportsEnabled:2"] = "grpc-web",
        }).Build();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddConfiguration(config);
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IConnectionAuthenticator>(new SingleCredentialAuthenticator(_credential, new PrincipalRef(_principal, "owner")));
        builder.Services.AddBazaarHostWire(builder.Configuration);
        var wire = HostComponents.All.Where(c => c.Manifest.Id == "wire" || (c.Manifest.Id.StartsWith("wire-", StringComparison.Ordinal) && c.Manifest.Id != "wire-discovery")).ToArray();
        builder.Services.AddCdaxModules(builder.Configuration, wire);
        _app = builder.Build();
        _app.MapBazaarWireTransports();
        await _app.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Welcome_over_the_floor_offers_every_installed_transport_and_codec()
    {
        var welcome = await ConnectWebSocketAsync(subprotocols: []);

        Assert.Equal("json", welcome.Codec);
        Assert.Equal(_transports, Flag(welcome, "transports"));
        var codecs = welcome.Capabilities.Single(c => c.StartsWith("codecs:", StringComparison.Ordinal))["codecs:".Length..].Split(',');
        Assert.Equal("json", codecs[0]);
        Assert.Equal(_allCodecs.Order(), codecs.Order());
        Assert.NotNull(welcome.Offers);
        Assert.Equal(_transports, welcome.Offers!.Select(o => o.Transport).Order());
        Assert.All(welcome.Offers!, o => Assert.Equal(_allCodecs.Order(), o.Codecs.Order()));
    }

    [Fact]
    public async Task A_websocket_client_can_name_cbor_in_the_upgrade()
    {
        var welcome = await ConnectWebSocketAsync(subprotocols: ["bazaar.v1.cbor"]);

        Assert.Equal("cbor", welcome.Codec);
    }

    [Fact]
    public async Task A_client_connects_over_grpc_and_cbor()
    {
        var connector = new GrpcWireConnector(new GrpcConnectorOptions
        {
            CredentialProvider = _ => ValueTask.FromResult<string?>(_credential),
            HttpHandlerFactory = () => _app.GetTestServer().CreateHandler(),
            DeviceId = "device-1",
        });
        var offer = new TransportOffer(WireNames.Grpc, "http://localhost", "h2", _allCodecs);
        await using var connection = await connector.ConnectAsync(offer, ["cbor", "json"], TestContext.Current.CancellationToken);
        var codec = _app.Services.GetServices<IWireCodec>().Single(c => c.Name == "cbor");

        await connection.SendAsync(Encode(codec, Hello(codec)), TestContext.Current.CancellationToken);
        var reply = await connection.ReceiveAsync(TestContext.Current.CancellationToken);
        var envelope = codec.Decode(reply.Frame.Span);
        var welcome = codec.DecodePayload<Welcome>(envelope);

        Assert.Equal("cbor", connection.Profile.Codec);
        Assert.Equal("grpc", connection.Profile.Transport);
        Assert.Equal("cbor", welcome.Codec);
        Assert.Equal(_principal, welcome.PrincipalId);
        Assert.Equal(_transports, Flag(welcome, "transports"));
    }

    [Fact]
    public async Task Welcome_echoes_the_hash_of_the_transports_and_codecs_the_client_sent()
    {
        var welcome = await ConnectWebSocketAsync(subprotocols: [], transports: ["ws", "grpc"]);

        Assert.Equal(WireNegotiator.OfferHash(["ws", "grpc"], ["json"]), welcome.OfferHash);
        Assert.Null((await ConnectWebSocketAsync(subprotocols: [])).OfferHash);
    }

    private async Task<Welcome> ConnectWebSocketAsync(string[] subprotocols, string[]? transports = null)
    {
        var client = _app.GetTestServer().CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.Authorization = "Bearer " + _credential;
        foreach (var p in subprotocols) client.SubProtocols.Add(p);
        using var socket = await client.ConnectAsync(new Uri("ws://localhost/ws"), TestContext.Current.CancellationToken);
        var name = subprotocols.Length == 0 ? "json" : subprotocols[0]["bazaar.v1.".Length..];
        var codec = _app.Services.GetServices<IWireCodec>().Single(c => c.Name == name);
        var frame = Encode(codec, Hello(codec, transports));
        await socket.SendAsync(frame, codec.IsBinary ? WebSocketMessageType.Binary : WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
        return codec.DecodePayload<Welcome>(codec.Decode(buffer.AsSpan(0, result.Count)));
    }

    private static IEnumerable<string> Flag(Welcome welcome, string name) =>
        welcome.Capabilities.Single(c => c.StartsWith(name + ":", StringComparison.Ordinal))[(name.Length + 1)..].Split(',').Order();

    private static Envelope Hello(IWireCodec codec, string[]? transports = null) => new(
        1, WireTypes.Hello, EnvelopeKind.Request, "hello-1", null, null, null, null,
        codec.EncodePayload(new Hello(1, 1, 0, [codec.Name], "device-1", "windows", "0.1.0", null, null, transports)));

    private static byte[] Encode(IWireCodec codec, Envelope envelope)
    {
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(envelope, writer);
        return writer.WrittenSpan.ToArray();
    }

    private sealed class SingleCredentialAuthenticator(string credential, PrincipalRef principal) : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? presented, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(presented?.Value == credential ? AuthResult.Success(principal) : AuthResult.Fail("unknown credential"));
    }
}
