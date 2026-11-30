using Cdax.Settings;

namespace Bazaar.Conduit.Settings;

/// <summary>How the <c>cloudflared</c> module runs: a named tunnel on an operator domain, or a quick tunnel with a changing address.</summary>
public enum CloudflaredMode
{
    /// <summary>A named tunnel with a registered domain (the recommended default).</summary>
    Named,

    /// <summary>A quick tunnel: no account, address changes on every start.</summary>
    Quick,
}

/// <summary>One route class of the rate-limit keys (doc 49 section 5): its name in the key, the pair of keys, and the floor ceiling.</summary>
/// <param name="Route">Route class name as it appears in the key: <c>sign-in</c>, <c>read</c>, <c>write</c>, <c>webhook-ingress</c>, <c>streaming</c> or <c>file-upload</c>.</param>
/// <param name="Limit"><c>conduit.rate.&lt;route&gt;.limit</c>: requests per window, per source.</param>
/// <param name="Window"><c>conduit.rate.&lt;route&gt;.window</c>: window in seconds.</param>
/// <param name="MaxPerSecond">Floor: the highest per-source rate (limit divided by window) an operator may set.</param>
public sealed record ConduitRateRouteSettings(string Route, SettingKey<int> Limit, SettingKey<int> Window, double MaxPerSecond);

/// <summary>
/// The Conduit keys of docs/design/39-conduit-remote-connectivity.md (settings table). All are install scope and changed by the owner.
/// Anything that opens exposure (a tunnel, a port, a relay, a changed binary) needs Tier 2 approval, because opening a port or starting a
/// tunnel is an owner-approved action (doc 39 security notes). Turning a module off, or tightening, never waits. Tunnel tokens are secrets
/// (doc 14) and are not settings. The table's mixed-case <c>Conduit.relay.url</c> and <c>Conduit.tor.enabled</c> are spelled lower-case here,
/// like every other key.
/// </summary>
public static class ConduitSettings
{
    /// <summary>The setup wizard writes as the operator and the owner approves, so both roles may change a Conduit key (like the status bind).</summary>
    private static readonly SettingRole _ownerOrOperator = SettingRole.Owner | SettingRole.Operator;

    private const string _timeoutName = "conduit.connect_timeout_ms";
    private const string _refreshName = "conduit.offer_refresh_seconds";

    /// <summary><c>conduit.lan.enabled</c>: LAN discovery (doc 39 module <c>lan-mdns</c>).</summary>
    public static readonly SettingKey<bool> LanEnabled = Flag("conduit.lan.enabled", true, false, "Offer a LAN address to clients on the same network.");

    /// <summary><c>conduit.port-forward.enabled</c>.</summary>
    public static readonly SettingKey<bool> PortForwardEnabled = Flag("conduit.port-forward.enabled", false, true, "Publish an operator-configured public host and port.");

    /// <summary><c>conduit.port-forward.public_host</c>.</summary>
    public static readonly SettingKey<string> PortForwardPublicHost = Text("conduit.port-forward.public_host", "The public host name or address of the operator's port forward.", HostCheck);

    /// <summary><c>conduit.port-forward.probe_url</c>: where the module checks the forward from outside.</summary>
    public static readonly SettingKey<string> PortForwardProbeUrl = new(
        "conduit.port-forward.probe_url", string.Empty, SettingScope.Install, _ownerOrOperator,
        "An https URL that returns the server id, used to mark a port-forward offer verified. Empty skips the probe.",
        validate: value => value.Length == 0 || IsHttpsUrl(value) ? null : "must be empty or an https URL.");

    /// <summary><c>conduit.upnp-natpmp.enabled</c>.</summary>
    public static readonly SettingKey<bool> UpnpNatpmpEnabled = Flag("conduit.upnp-natpmp.enabled", false, true, "Open the port on the router with UPnP or NAT-PMP.");

    /// <summary><c>conduit.cloudflared.enabled</c>.</summary>
    public static readonly SettingKey<bool> CloudflaredEnabled = Flag("conduit.cloudflared.enabled", false, true, "Reach the server through a Cloudflare tunnel. Cloudflare ends TLS and sees plaintext.");

    /// <summary><c>conduit.cloudflared.mode</c>: <c>named</c> or <c>quick</c>.</summary>
    public static readonly SettingKey<CloudflaredMode> CloudflaredModeKey = new(
        "conduit.cloudflared.mode", CloudflaredMode.Named, SettingScope.Install, _ownerOrOperator,
        "named: a tunnel on the operator's registered domain. quick: no account, and the address changes on every start.",
        ApprovalTier.Tier2,
        requiresApprovalFor: mode => mode == CloudflaredMode.Quick);

    /// <summary><c>conduit.cloudflared.hostname</c>: the public host of a named tunnel.</summary>
    public static readonly SettingKey<string> CloudflaredHostname = Text("conduit.cloudflared.hostname", "The public host name of the named Cloudflare tunnel.", HostCheck);

    /// <summary><c>conduit.cloudflared.binary_path</c>.</summary>
    public static readonly SettingKey<string> CloudflaredBinaryPath = Text("conduit.cloudflared.binary_path", "Path of the cloudflared program. Empty uses the pinned download.", null);

    /// <summary><c>conduit.allow-unpinned-tls-termination</c>: lets a client trust a tunnel's public CA instead of the server key pin.</summary>
    public static readonly SettingKey<bool> AllowUnpinnedTlsTermination = Flag(
        "conduit.allow-unpinned-tls-termination", false, true,
        "Let clients trust a tunnel's public certificate instead of checking the server key end to end. Audited; the wizard warns.");

    /// <summary><c>conduit.overlay-tailscale.enabled</c>.</summary>
    public static readonly SettingKey<bool> OverlayTailscaleEnabled = Flag("conduit.overlay-tailscale.enabled", false, true, "Offer the server's Tailscale address.");

    /// <summary><c>conduit.relay.enabled</c>.</summary>
    public static readonly SettingKey<bool> RelayEnabled = Flag("conduit.relay.enabled", false, true, "Use the operator relay for devices off the LAN and off an overlay.");

    /// <summary><c>conduit.relay.url</c>.</summary>
    public static readonly SettingKey<string> RelayUrl = new(
        "conduit.relay.url", string.Empty, SettingScope.Install, _ownerOrOperator,
        "The wss URL of the operator relay.", ApprovalTier.Tier2,
        validate: value => value.Length == 0 || value.StartsWith("wss://", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out _)
            ? null
            : "must be empty or a wss:// URL.");

    /// <summary><c>conduit.p2p.enabled</c>.</summary>
    public static readonly SettingKey<bool> P2pEnabled = Flag("conduit.p2p.enabled", false, true, "Try a direct peer-to-peer path through NAT with STUN.");

    /// <summary><c>conduit.p2p.stun_servers</c>.</summary>
    public static readonly SettingKey<IReadOnlyList<string>> P2pStunServers = new(
        "conduit.p2p.stun_servers", [], SettingScope.Install, _ownerOrOperator,
        "STUN servers for peer-to-peer, as host:port. The operator picks documented public servers.",
        validate: servers => servers.All(s => s.Contains(':', StringComparison.Ordinal) && s.Length > 2) ? null : "each entry must be host:port.");

    /// <summary><c>conduit.tor.enabled</c>.</summary>
    public static readonly SettingKey<bool> TorEnabled = Flag("conduit.tor.enabled", false, true, "Offer an onion address.");

    /// <summary><c>conduit.connect_timeout_ms</c>: how long a client waits for one path before trying the next.</summary>
    public static readonly SettingKey<int> ConnectTimeoutMs = new(
        _timeoutName, 4000, SettingScope.Install, _ownerOrOperator, "Milliseconds a client waits for one offer before trying the next.",
        validate: value => value is >= 250 and <= 60000 ? null : "must be 250 to 60000.");

    /// <summary><c>conduit.offer_refresh_seconds</c>: how often offers are re-published.</summary>
    public static readonly SettingKey<int> OfferRefreshSeconds = new(
        _refreshName, 60, SettingScope.Install, _ownerOrOperator, "Seconds between offer refreshes.",
        validate: value => value is >= 5 and <= 3600 ? null : "must be 5 to 3600.");

    /// <summary>Floor (doc 49 section 5): most failed sign-ins before a lockout.</summary>
    public const int MaxLockoutThreshold = 10;

    /// <summary>Floor (doc 49 section 5): longest lockout, in seconds (24 hours).</summary>
    public const int MaxLockoutCapSeconds = 24 * 60 * 60;

    /// <summary>Longest window any limit or lockout key may take, in seconds.</summary>
    public const int MaxWindowSeconds = 24 * 60 * 60;

    /// <summary>Longest rate-limit window, in seconds. A longer window would make the burst a token bucket allows unbounded.</summary>
    public const int MaxRateWindowSeconds = 3600;

    /// <summary><c>conduit.lockout.threshold</c>: failed sign-ins inside the window that start a lockout. Floor: at most 10.</summary>
    public static readonly SettingKey<int> LockoutThreshold = new(
        "conduit.lockout.threshold", 5, SettingScope.Install, _ownerOrOperator,
        "Failed sign-ins inside the window that lock an account or address. At most 10; lower is stricter.",
        validate: value => value is >= 1 and <= MaxLockoutThreshold ? null : $"must be 1 to {MaxLockoutThreshold} (the floor).");

    /// <summary><c>conduit.lockout.window</c>: seconds in which failed sign-ins are counted.</summary>
    public static readonly SettingKey<int> LockoutWindow = new(
        "conduit.lockout.window", 900, SettingScope.Install, _ownerOrOperator,
        "Seconds in which failed sign-ins are counted.",
        validate: value => value is >= 1 and <= MaxWindowSeconds ? null : $"must be 1 to {MaxWindowSeconds}.");

    /// <summary><c>conduit.lockout.base</c>: seconds of the first lockout. It must exist (at least 1) and doubles on each repeat.</summary>
    public static readonly SettingKey<int> LockoutBase = new(
        "conduit.lockout.base", 900, SettingScope.Install, _ownerOrOperator,
        "Seconds of the first lockout. Each repeat lockout doubles it up to the cap. The backoff must exist, so zero is refused.",
        validate: value => value is >= 1 and <= MaxLockoutCapSeconds ? null : $"must be 1 to {MaxLockoutCapSeconds}; the backoff must exist.");

    /// <summary><c>conduit.lockout.cap</c>: longest lockout in seconds. Floor: at most 24 hours.</summary>
    public static readonly SettingKey<int> LockoutCap = new(
        "conduit.lockout.cap", MaxLockoutCapSeconds, SettingScope.Install, _ownerOrOperator,
        "Longest lockout in seconds, reached by doubling. At most 24 hours (86400); lower is stricter.",
        validate: value => value is >= 1 and <= MaxLockoutCapSeconds ? null : $"must be 1 to {MaxLockoutCapSeconds} (the floor).");

    /// <summary>Rate-limit keys, one pair per route class (doc 49 section 5). Defaults are the shipped PLANNED values; ceilings are the floor.</summary>
    public static IReadOnlyList<ConduitRateRouteSettings> RateRoutes { get; } =
    [
        RateRoute("sign-in", 10, 60, 1),
        RateRoute("read", 20, 1, 20),
        RateRoute("write", 10, 1, 10),
        RateRoute("webhook-ingress", 30, 1, 50),
        RateRoute("streaming", 2, 1, 5),
        RateRoute("file-upload", 1, 1, 2),
    ];

    /// <summary>Every Conduit key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        LanEnabled, PortForwardEnabled, PortForwardPublicHost, PortForwardProbeUrl, UpnpNatpmpEnabled,
        CloudflaredEnabled, CloudflaredModeKey, CloudflaredHostname, CloudflaredBinaryPath, AllowUnpinnedTlsTermination,
        OverlayTailscaleEnabled, RelayEnabled, RelayUrl, P2pEnabled, P2pStunServers, TorEnabled,
        ConnectTimeoutMs, OfferRefreshSeconds,
        LockoutThreshold, LockoutWindow, LockoutBase, LockoutCap,
        .. RateRoutes.SelectMany(route => new SettingDefinition[] { route.Limit, route.Window }),
    ];

    /// <summary>
    /// Checks one route's limit and window together against the floor. A key alone cannot know its partner, so the validators only bound each
    /// value on its own and this check refuses a pair whose rate is above the route's ceiling. Returns null when the pair is within the floor.
    /// </summary>
    public static string? CheckRateFloor(ConduitRateRouteSettings route, int limit, int windowSeconds)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (limit <= 0 || windowSeconds <= 0)
            return "limit and window must be positive.";
        return (double)limit / windowSeconds > route.MaxPerSecond
            ? $"{route.Route} may not exceed {route.MaxPerSecond} requests per second."
            : null;
    }

    private static ConduitRateRouteSettings RateRoute(string route, int limit, int windowSeconds, double maxPerSecond)
    {
        var maxLimit = (int)(maxPerSecond * MaxRateWindowSeconds);
        var limitKey = new SettingKey<int>(
            $"conduit.rate.{route}.limit", limit, SettingScope.Install, _ownerOrOperator,
            $"Requests allowed per window for {route}, per principal and per client address. At most {maxPerSecond} per second with the window; lower is stricter.",
            validate: value => value >= 1 && value <= maxLimit ? null : $"must be 1 to {maxLimit} (the floor).");
        var windowKey = new SettingKey<int>(
            $"conduit.rate.{route}.window", windowSeconds, SettingScope.Install, _ownerOrOperator,
            $"Window in seconds for the {route} limit.",
            validate: value => value is >= 1 and <= MaxRateWindowSeconds ? null : $"must be 1 to {MaxRateWindowSeconds}.");
        return new ConduitRateRouteSettings(route, limitKey, windowKey, maxPerSecond);
    }

    /// <summary>A switch. Turning it on needs Tier 2 approval when <paramref name="exposes"/>; turning it off never waits.</summary>
    private static SettingKey<bool> Flag(string name, bool defaultValue, bool exposes, string description) =>
        new(name, defaultValue, SettingScope.Install, _ownerOrOperator, description,
            exposes ? ApprovalTier.Tier2 : ApprovalTier.None,
            requiresApprovalFor: exposes ? enabled => enabled : null);

    /// <summary>A text setting, empty by default. A non-empty value needs Tier 2 approval, because it changes what is exposed.</summary>
    private static SettingKey<string> Text(string name, string description, Func<string, string?>? check) =>
        new(name, string.Empty, SettingScope.Install, _ownerOrOperator, description, ApprovalTier.Tier2,
            validate: check, requiresApprovalFor: value => value.Length > 0);

    private static string? HostCheck(string value) =>
        value.Length == 0 || Uri.CheckHostName(value) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? null
            : "must be empty or a valid host name or address.";

    private static bool IsHttpsUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}

/// <summary>Registers the Conduit keys with the settings registry, so the setup plan, wizard and admin panel know them.</summary>
public sealed class ConduitSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ConduitSettings.All;
}
