using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Discovery;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Wire.Codecs;

/// <summary>One installed codec: the id the wire uses, offered to clients and to the discovery route (doc 90 sections 2 and 6).</summary>
internal sealed class CodecDiscoveryContribution(string codec) : IWireDiscoveryContribution
{
    public IReadOnlyList<string> Transports { get; } = [];

    public IReadOnlyList<string> Codecs { get; } = [codec];
}

/// <summary>The <c>cbor</c> wire codec as a Bazaar Component (doc 90 section 2). Registered after the JSON floor, so JSON stays first until the spike ranks the codecs.</summary>
public sealed class CborCodecComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-codec-cbor";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:codec:cbor"],
        Description: "Optional wire codec that encodes Bazaar frames as CBOR.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireCodec, Bazaar.Wire.Codec.Cbor.CborWireCodec>());
        services.AddSingleton<IWireDiscoveryContribution>(new CodecDiscoveryContribution("cbor"));
    }
}

/// <summary>The <c>msgpack</c> wire codec as a Bazaar Component (doc 90 section 2). Registered after the JSON floor, so JSON stays first until the spike ranks the codecs.</summary>
public sealed class MessagePackCodecComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-codec-msgpack";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:codec:msgpack"],
        Description: "Optional wire codec that encodes Bazaar frames as MessagePack.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireCodec, Bazaar.Wire.Codec.MessagePack.MsgPackWireCodec>());
        services.AddSingleton<IWireDiscoveryContribution>(new CodecDiscoveryContribution("msgpack"));
    }
}

/// <summary>The <c>memorypack</c> wire codec as a Bazaar Component (doc 90 section 2). Registered after the JSON floor, so JSON stays first until the spike ranks the codecs.</summary>
public sealed class MemoryPackCodecComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-codec-memorypack";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:codec:memorypack"],
        Description: "Optional wire codec that encodes Bazaar frames as MemoryPack.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireCodec, Bazaar.Wire.Codec.MemoryPack.MemoryPackWireCodec>());
        services.AddSingleton<IWireDiscoveryContribution>(new CodecDiscoveryContribution("memorypack"));
    }
}

/// <summary>The <c>protobuf</c> wire codec as a Bazaar Component (doc 90 section 2). Registered after the JSON floor, so JSON stays first until the spike ranks the codecs.</summary>
public sealed class ProtobufCodecComponent : ICdaxModule
{
    /// <summary>Component id, also the key under <c>Cdax:Modules</c>.</summary>
    public const string Id = "wire-codec-protobuf";

    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: Id,
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["wire:codec:protobuf"],
        Description: "Optional wire codec that encodes Bazaar frames as Protobuf.",
        Tags: ["wire", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireCodec, Bazaar.Wire.Codec.Protobuf.ProtobufWireCodec>());
        services.AddSingleton<IWireDiscoveryContribution>(new CodecDiscoveryContribution("protobuf"));
    }
}
