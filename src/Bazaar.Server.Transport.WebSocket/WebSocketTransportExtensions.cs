using Bazaar.Contracts.Wire.Codec;
using Bazaar.Wire.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Transport.WebSocket;

/// <summary>Registration and endpoint of the WebSocket wire transport (doc 90 sections 2 and 4.2).</summary>
public static class WebSocketTransportExtensions
{
    /// <summary>Adds the transport. The connection layer supplies <see cref="IWireConnectionHandoff"/>.</summary>
    public static IServiceCollection AddBazaarWebSocketTransport(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<WebSocketTransportOptions>().Bind(configuration.GetSection(WebSocketTransportOptions.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireTransportListener, WebSocketTransportListener>());
        return services;
    }

    /// <summary>
    /// Enables WebSockets and maps the socket endpoint at <see cref="WebSocketTransportOptions.Path"/>. A client that names codecs in
    /// <c>Sec-WebSocket-Protocol: bazaar.v1.&lt;codec&gt;</c> gets the first one the server has (Mode A); one that names none keeps
    /// the floor codec until <c>hello</c> picks (Mode B, doc 90 section 4.2).
    /// </summary>
    public static WebApplication UseBazaarWebSocketTransport(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var options = app.Services.GetRequiredService<IOptions<WebSocketTransportOptions>>().Value;
        var stopping = app.Lifetime.ApplicationStopping;
        app.UseWebSockets();
        app.MapGet(options.Path, async (HttpContext http, IWireConnectionHandoff handoff, IEnumerable<IWireCodec> codecs) =>
        {
            if (!http.WebSockets.IsWebSocketRequest)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            // A stop is under way and the live sockets are being closed with 1001: do not take a new one that would outlive the stop.
            if (stopping.IsCancellationRequested)
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            // Credentials never travel in clear text off the machine unless the operator allowed an overlay network.
            var remote = http.Connection.RemoteIpAddress;
            if (!http.Request.IsHttps && !options.AllowPlaintextOverlay && remote is not null && !System.Net.IPAddress.IsLoopback(remote))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var header = http.Request.Headers.Authorization.ToString();
            var credential = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;

            var installed = codecs.Select(c => c.Name).ToArray();
            var offered = WireNegotiator.ParseSubprotocols(http.Request.Headers.SecWebSocketProtocol.ToString());
            var picked = offered.Count == 0 ? null : WireNegotiator.PickCodec(offered, installed);
            if (offered.Count > 0 && picked is null)
            {
                // The client named codecs and none is served: refuse instead of guessing (doc 90 section 4.2).
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            using var socket = picked is null
                ? await http.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false)
                : await http.WebSockets.AcceptWebSocketAsync(WireNegotiator.SubprotocolPrefix + picked).ConfigureAwait(false);
            var profile = new WireProfile(WireNames.WebSocket, picked ?? WireNames.Json);
            await using var connection = new WebSocketWireConnection(socket, profile, codecChosenAtConnect: picked is not null);
            await handoff.HandleUnauthenticatedAsync(connection, credential, http.RequestAborted).ConfigureAwait(false);
        });
        return app;
    }
}
