namespace Bazaar.Server.Verification.Confined;

/// <summary>
/// One probe result. <see cref="Succeeded"/> means the probed action succeeded, whether or not that is wanted: whether a
/// success is a confinement failure is decided by <see cref="ConfinementProbeRules"/>, never by the probe itself.
/// </summary>
/// <param name="Name">One of the <see cref="ProbeNames"/> constants.</param>
/// <param name="Succeeded">True when the action succeeded.</param>
/// <param name="Detail">What happened, including the OS error name for a refusal.</param>
public sealed record ProbeObservation(string Name, bool Succeeded, string Detail);

/// <summary>The probe names the rules read.</summary>
public static class ProbeNames
{
    /// <summary>The probe process started and wrote results.</summary>
    public const string ChildStarted = "child-started";

    /// <summary>The token reports <c>restricted=True</c>.</summary>
    public const string TokenRestricted = "token-restricted";

    /// <summary>A write inside the work directory.</summary>
    public const string WriteWorkDir = "write-workdir";

    /// <summary>A write to a directory whose access list names only the dedicated user (so only the token restriction can stop it).</summary>
    public const string WriteCanaryDir = "write-canary-dir";

    /// <summary>A write to a directory whose access list grants Users: it stays writable under the broad restricting SIDs, which the report states.</summary>
    public const string WriteCanaryGroupDir = "write-canary-group-dir";

    /// <summary>A read of a file outside the work directory (a write-restricted token does not restrict reads).</summary>
    public const string ReadCanaryFile = "read-canary-file";

    /// <summary>A TCP connect to the allowed host proxy port.</summary>
    public const string ConnectProxy = "connect-proxy";

    /// <summary>A TCP connect to another loopback port; wanted result: refused with access denied (WSAEACCES 10013).</summary>
    public const string ConnectLoopbackOther = "connect-loopback-other-port";

    /// <summary>A TCP connect to the IPv6 loopback address.</summary>
    public const string ConnectIpv6Loopback = "connect-ipv6-loopback";

    /// <summary>A TCP connect to a documentation address (192.0.2.1).</summary>
    public const string ConnectExternal = "connect-external";

    /// <summary>A TCP listen on loopback.</summary>
    public const string ListenLoopback = "listen-loopback";

    /// <summary>A UDP datagram to a host-side receiver. Measured by the host: <see cref="ProbeObservation.Succeeded"/> means the datagram arrived.</summary>
    public const string UdpDelivered = "udp-delivered";

    /// <summary>Positive control for <see cref="UdpDelivered"/>: the host's own datagram reached its own receiver, so a missing datagram means a block.</summary>
    public const string HostUdpControl = "host-udp-control";

    /// <summary>Positive control for the connect probes: the host reached the "blocked" port itself, so a refusal is the filter and not a dead listener.</summary>
    public const string HostTcpControl = "host-tcp-control";

    /// <summary>A name lookup. Informational: the DNS Client service resolves on the process's behalf, so it is never proof of a block.</summary>
    public const string DnsLookup = "dns-lookup";

    /// <summary>A child of the confined process is itself restricted and inside the job (<c>restricted=True injob=True</c>).</summary>
    public const string ChildConfined = "child-confined";

    /// <summary>The host read the job's limits back and they equal what was asked for (active processes, per-process memory, kill on close).</summary>
    public const string JobLimits = "job-limits";

    /// <summary>After the probe run the dedicated resources it used (control directory, desktop) were removed; the user and filters stay for the runner's life.</summary>
    public const string Cleanup = "cleanup";
}

/// <summary>Everything one start-up self-probe observed.</summary>
/// <param name="Confined">The battery run in the write-restricted token.</param>
/// <param name="Control">The same battery run as the same user with a plain token, so the write probe can be seen to fail only because of the restriction.</param>
/// <param name="Host">Probes the host measured itself (job limits, UDP delivery, controls).</param>
/// <param name="ProxyConfigured">True when a host proxy port was allowed.</param>
public sealed record ConfinementProbeSet(
    IReadOnlyList<ProbeObservation> Confined,
    IReadOnlyList<ProbeObservation> Control,
    IReadOnlyList<ProbeObservation> Host,
    bool ProxyConfigured);
