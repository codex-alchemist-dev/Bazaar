using Bazaar.Server.Transport.Grpc;
using Bazaar.Server.Transport.WebSocket;
using Bazaar.Server.Transport.WebTransport;
using Cdax.Core.Hosting;
using Microsoft.Extensions.DependencyInjection;

// The WebTransport module is preview-gated in .NET 11 and ships off (doc 90 section 9); the host opts in here and in HostComponents only.
#pragma warning disable CA2252
namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Mounts the endpoint of every wire transport module that is installed and enabled (doc 90 section 2). Each transport is a component in
/// <see cref="HostComponents"/>; this only calls the mapping each module ships, so the host holds no transport logic.
/// </summary>
public static class WireTransportEndpoints
{
    /// <summary>Maps <c>ws</c>, <c>grpc</c> (with <c>grpc-web</c> when on) and <c>webtransport</c> while their components are enabled.</summary>
    public static WebApplication MapBazaarWireTransports(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (CdaxModuleRegistration.IsEnabled(app.Configuration, WebSocketTransportComponent.Id))
        {
            app.UseBazaarWebSocketTransport();
        }

        if (CdaxModuleRegistration.IsEnabled(app.Configuration, GrpcTransportComponent.Id))
        {
            app.UseBazaarGrpcTransport();
            app.MapBazaarGrpcTransport();
        }

        if (CdaxModuleRegistration.IsEnabled(app.Configuration, WebTransportComponent.Id) && app.Services.GetService<WebTransportWireListener>() is { } listener)
        {
            app.UseWebTransportWire(listener);
        }

        return app;
    }
}
