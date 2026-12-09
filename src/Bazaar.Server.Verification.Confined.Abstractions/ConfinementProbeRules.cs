using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined;

/// <summary>The verdict of the start-up self-probe: whether the launcher may run anything, why not, and the honest per-restriction report.</summary>
/// <param name="Tested">True only when every required property was proved and the positive controls prove the probes can fail.</param>
/// <param name="Reasons">Why <see cref="Tested"/> is false. Empty when it is true.</param>
/// <param name="Report">The enforcement report for the launcher's kind. Built even when untested, with every restriction <see cref="EnforcementLevel.None"/>.</param>
public sealed record ConfinementVerdict(bool Tested, IReadOnlyList<string> Reasons, EnforcementReport Report);

/// <summary>
/// The pure rules of the start-up self-probe (doc 48 section 2.1 "Command runner profile": the runner starts only after real probes
/// show a write outside the work directory fails and a connection to a non-allowlisted address fails). Nothing here touches the OS, so
/// the same rules decide on every host and a test can feed them any observations. A probe that did not run is a probe that failed,
/// and a limit is never reported as stronger than it was measured (spike S-CONFINED limits 1 to 8).
/// </summary>
public static class ConfinementProbeRules
{
    /// <summary>Evaluates one probe set.</summary>
    /// <param name="providerKind">The provider's kind name for the report.</param>
    /// <param name="instanceKind">The instance kind the report covers.</param>
    /// <param name="probes">What the probes observed.</param>
    public static ConfinementVerdict Evaluate(string providerKind, string instanceKind, ConfinementProbeSet probes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceKind);
        ArgumentNullException.ThrowIfNull(probes);

        var confined = Index(probes.Confined);
        var control = Index(probes.Control);
        var host = Index(probes.Host);
        var reasons = new List<string>();

        void Need(bool condition, string reason)
        {
            if (!condition)
            {
                reasons.Add(reason);
            }
        }

        Need(confined.Count > 0, "the confined probe process produced no results");
        Need(confined.TryGetValue(ProbeNames.TokenRestricted, out var token) && token.Succeeded && token.Detail.Contains("restricted=True", StringComparison.Ordinal), "the token is not write-restricted");
        Need(Ok(confined, ProbeNames.WriteWorkDir), "a write inside the work directory failed");
        Need(Blocked(confined, ProbeNames.WriteCanaryDir), "a write outside the work directory succeeded or did not run");
        Need(Ok(control, ProbeNames.WriteCanaryDir), "positive control: the plain token of the same user could not write the canary directory either, so the write probe proves nothing");
        Need(Ok(host, ProbeNames.HostTcpControl), "positive control: the host could not reach the probe port itself, so a refusal would not prove a filter");
        foreach (var name in new[] { ProbeNames.ConnectLoopbackOther, ProbeNames.ConnectIpv6Loopback, ProbeNames.ConnectExternal })
        {
            Need(Refused(confined, name), $"{name}: not refused by the filter (wanted access denied)");
        }

        Need(Blocked(confined, ProbeNames.ListenLoopback), "the confined user could listen");
        Need(Ok(host, ProbeNames.HostUdpControl), "positive control: the host's own datagram did not reach its receiver, so a missing datagram would not prove a filter");
        Need(Blocked(host, ProbeNames.UdpDelivered), "a datagram from the confined user reached the host receiver");
        if (probes.ProxyConfigured)
        {
            Need(Ok(confined, ProbeNames.ConnectProxy), "the allowed host proxy port was not reachable");
        }
        else
        {
            Need(Blocked(confined, ProbeNames.ConnectProxy) || !confined.ContainsKey(ProbeNames.ConnectProxy), "no proxy is configured but the proxy port was reachable");
        }

        Need(confined.TryGetValue(ProbeNames.ChildConfined, out var child) && child.Succeeded && child.Detail.Contains("restricted=True", StringComparison.Ordinal) && child.Detail.Contains("injob=True", StringComparison.Ordinal), "a child of the confined process is not restricted and inside the job");
        Need(Ok(host, ProbeNames.JobLimits), "the job limits read back differ from the limits asked for");
        Need(Ok(host, ProbeNames.Cleanup), "the probe run left its dedicated resources behind");

        var tested = reasons.Count == 0;
        return new ConfinementVerdict(tested, reasons, tested ? BuildReport(providerKind, instanceKind, confined, probes.ProxyConfigured) : AllNone(providerKind, instanceKind, reasons));
    }

    private static EnforcementReport AllNone(string providerKind, string instanceKind, IReadOnlyList<string> reasons)
    {
        var why = "The start-up probes did not pass: " + string.Join("; ", reasons);
        return new EnforcementReport(providerKind, instanceKind, Enum.GetValues<EnforcedRestriction>().Select(r => RestrictionFinding.None(r, why)));
    }

    // Reached only when every required probe passed. Each Full names the probe that proved it; the limits the spike measured are Partial or None with the gap named.
    private static EnforcementReport BuildReport(string providerKind, string instanceKind, Dictionary<string, ProbeObservation> confined, bool proxyConfigured)
    {
        var findings = new List<RestrictionFinding>
        {
            RestrictionFinding.Full(
                EnforcedRestriction.DefaultDenyEgress,
                "wfp-user-sid: tcp connect to other loopback port, ipv6 loopback and an external address refused with access denied; listen refused; udp datagram undelivered; positive controls passed"),
            proxyConfigured
                ? RestrictionFinding.Full(EnforcedRestriction.ProxyOnlyPath, "wfp-user-sid: the host proxy port was reachable while every other destination was refused")
                : RestrictionFinding.None(EnforcedRestriction.ProxyOnlyPath, "No host proxy path is configured, so nothing can leave and there is no proxy path to enforce."),
            RestrictionFinding.Partial(
                EnforcedRestriction.NoDirectDns,
                "Name lookups are made by the DNS Client service on the process's behalf, so the user-SID filter does not block them and a query can leave the machine (spike S-CONFINED limit 7). Treat DNS as an exfiltration channel."),
            RestrictionFinding.Partial(
                EnforcedRestriction.MountsLimitedToDeclared,
                "Writes outside the work directory are refused only where the directory's access list names no group that the restricting SIDs share: a directory that grants Users or Authenticated Users write stays writable (probed: "
                + Describe(confined, ProbeNames.WriteCanaryGroupDir) + "). Reads are not restricted at all (probed: " + Describe(confined, ProbeNames.ReadCanaryFile) + "). SMB shares are not confined by the filter (spike limit 2)."),
            RestrictionFinding.None(
                EnforcedRestriction.NoHostDeviceAccess,
                "Device, named-pipe and local-service access is governed only by access lists. The job's UI restrictions and the private desktop are applied but are not probed, and the anonymous-token and AF_HYPERV paths were not measured (spike limit 8)."),
            RestrictionFinding.Full(
                EnforcedRestriction.ChildProcessConfinement,
                "child-confined: a child of the confined process reported restricted=True injob=True; the job caps active processes and kills the tree on close"),
            RestrictionFinding.Partial(
                EnforcedRestriction.WritableStateDiscarded,
                "The dedicated user's token, logon, desktop and control directory are discarded; the caller's work directory is kept by design (the gate deletes its own clone)."),
            RestrictionFinding.None(EnforcedRestriction.DiskCap, "No disk quota is applied to the work directory."),
            RestrictionFinding.Full(EnforcedRestriction.MemoryCap, "job-limits: the per-process memory limit and the active process limit were read back from the job and equal the limits asked for"),
            proxyConfigured
                ? RestrictionFinding.None(EnforcedRestriction.NetworkOffByDefault, "A host proxy path is configured, so the network is on for this launcher.")
                : RestrictionFinding.Full(EnforcedRestriction.NetworkOffByDefault, "wfp-user-sid: no destination is allowed; every connect, listen and datagram probe was refused or undelivered"),
        };

        return new EnforcementReport(providerKind, instanceKind, findings);
    }

    private static string Describe(Dictionary<string, ProbeObservation> observations, string name) =>
        observations.TryGetValue(name, out var o) ? (o.Succeeded ? "succeeded" : "refused") : "not run";

    private static Dictionary<string, ProbeObservation> Index(IReadOnlyList<ProbeObservation> list)
    {
        var map = new Dictionary<string, ProbeObservation>(StringComparer.Ordinal);
        foreach (var o in list)
        {
            map[o.Name] = o;
        }

        return map;
    }

    private static bool Ok(Dictionary<string, ProbeObservation> map, string name) => map.TryGetValue(name, out var o) && o.Succeeded;

    // "Blocked" needs the probe to have run and failed: a missing probe is never a pass.
    private static bool Blocked(Dictionary<string, ProbeObservation> map, string name) => map.TryGetValue(name, out var o) && !o.Succeeded;

    private static bool Refused(Dictionary<string, ProbeObservation> map, string name) =>
        map.TryGetValue(name, out var o) && !o.Succeeded && o.Detail.Contains("AccessDenied", StringComparison.Ordinal);
}
