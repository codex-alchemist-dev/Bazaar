using System.Net;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Transport.QuicNative;

/// <summary>
/// The <c>quic</c> wire transport as a Bazaar Component (doc 90 sections 2 and 9). It needs a certificate, so it listens only when
/// <c>Bazaar:Wire:Quic</c> names <c>Listen</c> (<c>ip:port</c>) and <c>CertificatePath</c> (PKCS#12, optional <c>CertificatePassword</c>);
/// <c>Advertised</c> is the public <c>host:port</c>. Without them the module is installed and offers nothing. A platform without
/// MsQuic drops out of negotiation cleanly.
/// </summary>
public sealed class QuicTransportComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-transport-quic";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:transport:quic"],
        Description: "Optional wire transport that serves the Bazaar protocol over native QUIC.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var section = configuration.GetSection("Bazaar:Wire:Quic");
        var listen = section["Listen"];
        var certificatePath = section["CertificatePath"];
        if (!string.IsNullOrWhiteSpace(listen) && !string.IsNullOrWhiteSpace(certificatePath) && IPEndPoint.TryParse(listen, out var endpoint))
        {
            services.AddSingleton<IWireTransportListener>(sp => new QuicWireListener(new QuicWireListenerOptions
            {
                ListenEndPoint = endpoint,
                Certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, section["CertificatePassword"]),
                AdvertisedEndpoint = section["Advertised"],
                Codecs = [.. sp.GetServices<IWireCodec>().Select(c => c.Name)],
                MaxFrameBytes = (int.TryParse(configuration["Bazaar:Wire:MaxFrameKib"], out var kib) && kib > 0 ? kib : 256) * 1024,
            }));
        }

        services.AddSingleton<IWireDiscoveryContribution, QuicDiscoveryContribution>();
    }
}

/// <summary>Adds <c>quic</c> to the discovery route while a supported listener offers it (doc 90 section 6).</summary>
internal sealed class QuicDiscoveryContribution(IEnumerable<IWireTransportListener> listeners) : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports =>
        [.. listeners.Where(l => l.Transport == WireNames.Quic && l.IsSupported && l.Offers.Count > 0).Select(l => l.Transport)];

    public IReadOnlyList<string> Codecs => [];
}
