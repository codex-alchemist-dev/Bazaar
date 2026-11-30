namespace Bazaar.Contracts.Wire;

/// <summary>A client's position in one stream: the last <c>n</c> and <c>ev</c> it applied.</summary>
/// <param name="S">Stream name.</param>
/// <param name="After">Last <c>n</c> applied.</param>
/// <param name="EditAfter">Last <c>ev</c> applied.</param>
public sealed record StreamCursor(string S, long After, long EditAfter);

/// <summary>First message from a client (unless the credential rode in the upgrade header).</summary>
/// <param name="VersionMin">Lowest protocol major the client speaks.</param>
/// <param name="VersionMax">Highest protocol major the client speaks.</param>
/// <param name="Minor">Protocol minor the client implements at <paramref name="VersionMax"/>.</param>
/// <param name="Codecs">Codec names the client can decode, preferred first, such as <c>json</c>.</param>
/// <param name="DeviceId">Stable device id.</param>
/// <param name="DeviceClass">Device class the server uses to pick a UI profile, such as <c>windows</c> or <c>android</c>.</param>
/// <param name="ClientBuild">Client build string for diagnostics and upgrade checks.</param>
/// <param name="Credential">Credential, when it did not ride in the upgrade header.</param>
/// <param name="Cursors">Cursors for streams to resume, or null.</param>
/// <param name="Transports">
/// Minor addition (doc 90 section 4.4). Transport ids the client has installed, in its preference order. With <paramref name="Codecs"/> it is
/// hashed into <see cref="Welcome.OfferHash"/>. Null from a client that does not report it.
/// </param>
[WirePayload(WireTypes.Hello)]
public sealed record Hello(
    int VersionMin,
    int VersionMax,
    int Minor,
    IReadOnlyList<string> Codecs,
    string DeviceId,
    string DeviceClass,
    string ClientBuild,
    string? Credential,
    IReadOnlyList<StreamCursor>? Cursors,
    IReadOnlyList<string>? Transports = null);

/// <summary>Limits the server announces in <see cref="Welcome"/>; the client stays inside them.</summary>
/// <param name="MaxFrameBytes">Largest inbound frame.</param>
/// <param name="InflightRequestsMax">Concurrent requests allowed.</param>
/// <param name="ReplayPageSize">Entries per replay page.</param>
public sealed record WireLimits(int MaxFrameBytes, int InflightRequestsMax, int ReplayPageSize);

/// <summary>One way to reach the server, as <see cref="Welcome.Offers"/> lists it (doc 90 section 4.3). No secret belongs here.</summary>
/// <param name="Transport">Transport id: <c>ws</c>, <c>quic</c>, <c>grpc</c>, <c>grpc-web</c> or <c>webtransport</c>.</param>
/// <param name="Endpoint">URL, <c>host:port</c> or a path relative to the address the client already uses.</param>
/// <param name="Alpn">ALPN or subprotocol family, or null.</param>
/// <param name="Codecs">Codec names usable over this offer, in server preference order.</param>
public sealed record WireOffer(string Transport, string Endpoint, string? Alpn, IReadOnlyList<string> Codecs);

/// <summary>Server answer to <see cref="Hello"/>.</summary>
/// <param name="Version">Chosen protocol major.</param>
/// <param name="Minor">Server's protocol minor.</param>
/// <param name="Codec">Chosen codec name.</param>
/// <param name="PrincipalId">Authenticated principal.</param>
/// <param name="ServerTime">Server clock at welcome; clients never use local time for ordering.</param>
/// <param name="HeartbeatIntervalS">Server ping interval in seconds.</param>
/// <param name="HeartbeatTimeoutS">Silence, in seconds, after which the socket closes.</param>
/// <param name="Limits">Server limits.</param>
/// <param name="Capabilities">Capability flags; clients ignore ones they do not know.</param>
/// <param name="UiRevision">Current revision of the device's UI profile.</param>
/// <param name="UpgradeRequired">Set when no version overlaps; the socket then closes with 4426.</param>
/// <param name="MinimumBuild">With <paramref name="UpgradeRequired"/>: the lowest acceptable client build.</param>
/// <param name="SchemaVersion">
/// Minor addition. The server's database schema version (doc 04), so a client updater can tell whether a build matches the
/// server. Not the wire <c>SchemaHash</c> of doc 90, which identifies the wire schema. Null when the server does not report it.
/// </param>
/// <param name="PreviousMajorSupported">
/// Minor addition. The effective value of setting <c>wire.previous_major_supported</c>: whether the server also accepts the
/// previous protocol major. Null when the server does not report it.
/// </param>
/// <param name="Offers">
/// Minor addition (doc 90 section 4.3). Every transport the server has installed and enabled, with the codecs usable over it.
/// The same ids also ride in <paramref name="Capabilities"/> as <c>transports:ws,grpc</c> and <c>codecs:json,cbor</c>. Null when the server does not report it.
/// </param>
/// <param name="OfferHash">
/// Minor addition (doc 90 section 4.4). Lower-case hex SHA-256 over the transport and codec lists the client sent in <c>hello</c>, so a
/// client on a plaintext overlay can see that the lists were changed on the way. Null when the client sent no transport list.
/// </param>
[WirePayload(WireTypes.Welcome)]
public sealed record Welcome(
    int Version,
    int Minor,
    string Codec,
    Guid PrincipalId,
    DateTimeOffset ServerTime,
    int HeartbeatIntervalS,
    int HeartbeatTimeoutS,
    WireLimits Limits,
    IReadOnlyList<string> Capabilities,
    long UiRevision,
    bool? UpgradeRequired,
    string? MinimumBuild,
    string? SchemaVersion = null,
    bool? PreviousMajorSupported = null,
    IReadOnlyList<WireOffer>? Offers = null,
    string? OfferHash = null);
