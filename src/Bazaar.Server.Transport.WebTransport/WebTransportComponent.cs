using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Transport.WebTransport;

/// <summary>
/// The <c>webtransport</c> wire transport as a Bazaar Component (doc 90 sections 2 and 9). It ships off (owner card 2026-11-19): the
/// listener exists only when <c>Bazaar:Wire:WebTransport:Enabled</c> is true and <c>wire.transports.enabled</c> has not removed it.
/// <c>AdvertisedUrl</c> is the public URL; the credential is checked on the CONNECT request headers through <see cref="IWireTransportAuthenticator"/>.
/// The host mounts <see cref="WebTransportEndpointExtensions.UseWebTransportWire"/> when a listener is registered.
/// </summary>
public sealed class WebTransportComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-transport-webtransport";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Hard: a wire transport is meaningless without the wire module and its authenticator (IWireTransportAuthenticator).
        DependsOn: ["wire"],
        Provides: ["wire:transport:webtransport"],
        Description: "Optional wire transport that serves the Bazaar protocol over WebTransport.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection("Bazaar:Wire:WebTransport");
        if (!bool.TryParse(section["Enabled"], out var enabled) || !enabled) return;
        services.AddSingleton(sp =>
        {
            var authenticator = sp.GetRequiredService<IWireTransportAuthenticator>();
            return new WebTransportWireListener(new WebTransportWireListenerOptions
            {
                Enabled = true,
                Path = section["Path"] ?? "/wt",
                AdvertisedUrl = section["AdvertisedUrl"],
                Codecs = [.. sp.GetServices<IWireCodec>().Select(c => c.Name)],
                MaxFrameBytes = (int.TryParse(configuration["Bazaar:Wire:MaxFrameKib"], out var kib) && kib > 0 ? kib : 256) * 1024,
                Authorize = async http =>
                {
                    var header = http.Request.Headers.Authorization.ToString();
                    var credential = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
                    var result = await authenticator.AuthenticateAsync(credential, WireNames.WebTransport, null, http.RequestAborted).ConfigureAwait(false);
                    return result.Ok;
                },
            });
        });
        services.AddSingleton<IWireTransportListener>(sp => sp.GetRequiredService<WebTransportWireListener>());
        services.AddSingleton<IWireDiscoveryContribution, WebTransportDiscoveryContribution>();
    }
}

/// <summary>Adds <c>webtransport</c> to the discovery route while the listener offers it (doc 90 section 6).</summary>
internal sealed class WebTransportDiscoveryContribution(WebTransportWireListener listener) : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports => listener.Offers.Count > 0 ? [WireNames.WebTransport] : [];

    public IReadOnlyList<string> Codecs => [];
}
