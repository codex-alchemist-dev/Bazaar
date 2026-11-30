using System.Net.WebSockets;

namespace Bazaar.Client.Transport.WebSocket;

/// <summary>Settings of the <c>ws</c> connector.</summary>
public sealed class WebSocketConnectorOptions
{
    /// <summary>The address a relative offer endpoint (such as <c>/ws</c>) is resolved against; http becomes ws and https becomes wss. Null means every offer carries an absolute address.</summary>
    public Uri? BaseAddress { get; init; }

    /// <summary>Runs on the socket options before connecting: headers, proxy, certificate pin.</summary>
    public Action<ClientWebSocketOptions>? Configure { get; init; }

    /// <summary>The largest message accepted; a larger one closes the socket with 4400.</summary>
    public int MaxFrameBytes { get; init; } = 256 * 1024;

    /// <summary>True when frames of the named codec are binary. Default: every codec except <c>json</c>.</summary>
    public Func<string, bool> IsBinary { get; init; } = static codec => !string.Equals(codec, Bazaar.Wire.Abstractions.WireNames.Json, StringComparison.Ordinal);
}
