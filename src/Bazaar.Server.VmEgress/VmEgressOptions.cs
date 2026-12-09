using System.Collections.Immutable;
using System.Net;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// Operator settings for egress (doc 15 <c>security.egress.default_allowlist</c>, doc 16 <c>vm.egress.allowlist_change_approval</c>).
/// The limits below are safe shipped defaults. Nothing here can loosen the address refusals or the default-deny.
/// </summary>
public sealed record VmEgressOptions
{
    /// <summary>Lowest approval tier for allowlist growth (doc 16 floor: Tier 2). A lower value is raised to the floor.</summary>
    public const int ApprovalTierFloor = 2;

    /// <summary>
    /// <c>security.egress.default_allowlist</c>: seeded into an agent's first allowlist, no approval request (the owner approved it
    /// at setup). The shipped default is empty; setup fills in the package feed, GitHub API and model gateway entries.
    /// </summary>
    public ImmutableArray<string> DefaultAllowlist { get; init; } = [];

    /// <summary><c>vm.egress.allowlist_change_approval</c> as a tier number. Values below <see cref="ApprovalTierFloor"/> act as the floor.</summary>
    public int AllowlistChangeApprovalTier { get; init; } = ApprovalTierFloor;

    /// <summary>Tier actually used.</summary>
    public int EffectiveApprovalTier => Math.Max(AllowlistChangeApprovalTier, ApprovalTierFloor);

    /// <summary>
    /// Address of the agent's egress proxy as the guest sees it (doc 16 WP9). Null by default: with none set, the start guard refuses every
    /// VM, because egress cannot be enforced without it. Must parse as an IP address that is usable as a proxy address.
    /// </summary>
    public string? ProxyAddress { get; init; }

    /// <summary>
    /// TCP port of the egress proxy. 0 (the default) asks the proxy host for a free port; the enforcer always receives the bound port.
    /// Must be between 0 and 65535.
    /// </summary>
    public int ProxyPort { get; init; }

    /// <summary>Most simultaneous client connections one agent's proxy serves. More are closed at once.</summary>
    public int MaxConnectionsPerAgent { get; init; } = 64;

    /// <summary>Largest request head (request line and headers) in bytes. A larger one is refused with 431.</summary>
    public int MaxHeaderBytes { get; init; } = 16 * 1024;

    /// <summary>Most header lines in one request.</summary>
    public int MaxHeaderCount { get; init; } = 100;

    /// <summary>Time a client has to send a complete request head.</summary>
    public TimeSpan HeaderTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Time allowed to connect upstream.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A tunnel or request with no bytes in either direction for this long is closed.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Time the egress decider has to answer one request (doc 16 WP9, PROPOSED). Expiry is always a deny. Shipped default 5 seconds; the
    /// setting <c>vm.egress.decider_timeout</c> may change it between 1 and 30 seconds and can never turn expiry into an allow.
    /// </summary>
    public TimeSpan DeciderTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a held request waits for the owner's approval before it is denied as <c>hold_expired</c>.</summary>
    public TimeSpan DeciderHoldTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a held request asks the approval gate again.</summary>
    public TimeSpan DeciderHoldPoll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Audit rows of one kind (allow or deny) per agent in one window. Further events are counted and summarised.</summary>
    public int AuditRowsPerWindow { get; init; } = 20;

    /// <summary>Length of the audit rate window.</summary>
    public TimeSpan AuditWindow { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Checks ranges. Throws on a value that would disable a limit.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxConnectionsPerAgent, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxHeaderBytes, 256);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxHeaderCount, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(AuditRowsPerWindow, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(HeaderTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ConnectTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(IdleTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(AuditWindow, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(DeciderTimeout, TimeSpan.FromSeconds(VmEgressSettings.DeciderTimeoutMinSeconds));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(DeciderTimeout, TimeSpan.FromSeconds(VmEgressSettings.DeciderTimeoutMaxSeconds));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(DeciderHoldTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(DeciderHoldPoll, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(ProxyPort);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ProxyPort, 65535);
        if (ProxyAddress is not null && !(IPAddress.TryParse(ProxyAddress, out var proxy) && ProxyAddressRules.IsUsable(proxy)))
        {
            throw new ArgumentException("The egress proxy address must be a usable IP address (unicast, not wildcard, broadcast or multicast).", nameof(ProxyAddress));
        }
    }
}
