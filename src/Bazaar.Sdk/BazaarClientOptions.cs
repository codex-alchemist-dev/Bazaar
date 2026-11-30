using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Sdk;

/// <summary>Settings for one <see cref="BazaarClient"/> connection.</summary>
public sealed class BazaarClientOptions
{
    /// <summary>Stable id of this program, kept between runs so the server can recognise it.</summary>
    public required string DeviceId { get; init; }

    /// <summary>Class the server uses to pick a profile. SDK programs use <c>sdk</c>.</summary>
    public string DeviceClass { get; init; } = "sdk";

    /// <summary>Build string of the calling program, for the server's diagnostics.</summary>
    public required string ClientBuild { get; init; }

    /// <summary>Credential sent in <c>hello</c>. Null when it travels in the upgrade header (set it with the transport's configure callback).</summary>
    public string? Credential { get; init; }

    /// <summary>Protocol major the client speaks. Defaults to the one <c>Bazaar.Contracts</c> was built for.</summary>
    public int ProtocolMajor { get; init; } = WireProtocol.Major;

    /// <summary>Protocol minor the client implements.</summary>
    public int ProtocolMinor { get; init; } = WireProtocol.Minor;

    /// <summary>The codec. JSON is the only one this SDK ships.</summary>
    public IWireCodec Codec { get; init; } = new JsonWireCodec();

    /// <summary>How long to wait for the server's answer to the handshake.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a request waits for its answer before it fails with a <see cref="TimeoutException"/>. <see cref="Timeout.InfiniteTimeSpan"/> disables it.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Clock for heartbeat and timeouts; tests replace it.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
