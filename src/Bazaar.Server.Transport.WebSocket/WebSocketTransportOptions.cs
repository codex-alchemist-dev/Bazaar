namespace Bazaar.Server.Transport.WebSocket;

/// <summary>Settings of the <c>ws</c> transport. Read from the same <c>Bazaar:Wire</c> section as the wire limits, with the same key names.</summary>
public sealed class WebSocketTransportOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Bazaar:Wire";

    /// <summary>URL path of the socket endpoint.</summary>
    public string Path { get; set; } = "/ws";

    /// <summary><c>wire.allow_plaintext_overlay</c>: accept non-TLS sockets from non-loopback peers.</summary>
    public bool AllowPlaintextOverlay { get; set; }
}
