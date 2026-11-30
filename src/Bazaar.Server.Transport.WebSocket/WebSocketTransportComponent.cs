using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Wire.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Transport.WebSocket;

/// <summary>The <c>ws</c> wire transport as a Bazaar Component (doc 90 section 2). The host maps the endpoint with <c>UseBazaarWebSocketTransport</c> while this component is enabled.</summary>
public sealed class WebSocketTransportComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-transport-websocket";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:transport:ws"],
        Description: "Default wire transport that serves the Bazaar protocol over WebSocket.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarWebSocketTransport(configuration);
        services.AddSingleton<IWireDiscoveryContribution, WebSocketDiscoveryContribution>();
    }
}

/// <summary>Adds <c>ws</c> to the discovery route (doc 90 section 6).</summary>
internal sealed class WebSocketDiscoveryContribution : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [WireNames.WebSocket];

    public IReadOnlyList<string> Codecs { get; } = [];
}
