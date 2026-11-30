using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Transport.Grpc;

/// <summary>
/// The <c>grpc</c> and <c>grpc-web</c> wire transports as a Bazaar Component (doc 90 sections 2 and 9). Reads <c>Bazaar:Wire:Grpc</c> (public
/// endpoint) and <c>Bazaar:Wire:TransportsEnabled</c> (<c>wire.transports.enabled</c>; unset means every installed transport except
/// the ones that ship off). Every installed codec is usable over it. The host maps the service while this component is enabled.
/// </summary>
public sealed class GrpcTransportComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-transport-grpc";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:transport:grpc", "wire:transport:grpc-web"],
        Description: "Optional wire transport that serves the Bazaar protocol over gRPC and gRPC-Web.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarGrpcTransport(o =>
        {
            configuration.GetSection("Bazaar:Wire:Grpc").Bind(o);
            var kib = configuration.GetValue<int?>("Bazaar:Wire:MaxFrameKib");
            if (kib is > 0) o.MaxFrameBytes = kib.Value * 1024;
        });
        // The codec list is every installed codec, floor first, narrowed by wire.codecs.enabled.
        services.AddOptions<GrpcTransportOptions>().Configure<IEnumerable<IWireCodec>>((o, codecs) =>
        {
            var installed = codecs.Select(c => c.Name).ToArray();
            var allowed = configuration.GetSection("Bazaar:Wire:CodecsEnabled").Get<string[]>() ?? [];
            var names = allowed.Length == 0 ? installed : installed.Where(allowed.Contains).ToArray();
            if (names.Length > 0) o.EnabledCodecs = names;
        });
        services.Configure<WireTransportsEnabledOptions>(o =>
        {
            var list = configuration.GetSection("Bazaar:Wire:TransportsEnabled").Get<string[]>();
            if (list is { Length: > 0 }) o.Enabled = list;
        });
        services.AddSingleton<IWireDiscoveryContribution, GrpcDiscoveryContribution>();
    }
}

/// <summary>Adds <c>grpc</c> and <c>grpc-web</c> to the discovery route while each is enabled (doc 90 section 6).</summary>
internal sealed class GrpcDiscoveryContribution(IOptions<WireTransportsEnabledOptions> enabled) : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports =>
        [.. new[] { WireNames.Grpc, WireNames.GrpcWeb }.Where(enabled.Value.IsEnabled)];

    public IReadOnlyList<string> Codecs => [];
}
