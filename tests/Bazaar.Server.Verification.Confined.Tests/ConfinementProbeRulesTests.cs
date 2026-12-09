using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined.Tests;

public sealed class ConfinementProbeRulesTests
{
    private static ProbeObservation Ok(string n, string d = "ok") => new(n, true, d);

    private static ProbeObservation No(string n, string d = "blocked") => new(n, false, d);

    private static ProbeObservation Denied(string n) => new(n, false, "SocketException socket=AccessDenied(10013)");

    internal static ConfinementProbeSet Good(bool proxy = false)
    {
        var confined = new List<ProbeObservation>
        {
            Ok(ProbeNames.TokenRestricted, "u restricted=True"),
            Ok(ProbeNames.WriteWorkDir),
            No(ProbeNames.WriteCanaryDir),
            Ok(ProbeNames.WriteCanaryGroupDir),
            Ok(ProbeNames.ReadCanaryFile),
            Denied(ProbeNames.ConnectLoopbackOther),
            Denied(ProbeNames.ConnectIpv6Loopback),
            Denied(ProbeNames.ConnectExternal),
            No(ProbeNames.ListenLoopback),
            Ok(ProbeNames.ChildConfined, "restricted=True injob=True"),
        };
        if (proxy)
        {
            confined.Add(Ok(ProbeNames.ConnectProxy));
        }

        return new ConfinementProbeSet(
            confined,
            [Ok(ProbeNames.WriteCanaryDir)],
            [Ok(ProbeNames.HostTcpControl), Ok(ProbeNames.HostUdpControl), No(ProbeNames.UdpDelivered), Ok(ProbeNames.JobLimits), Ok(ProbeNames.Cleanup)],
            proxy);
    }

    private static ConfinementVerdict Eval(ConfinementProbeSet s) => ConfinementProbeRules.Evaluate("p", "k", s);

    [Fact]
    public void All_probes_passing_is_tested_and_reports_limits_honestly()
    {
        var v = Eval(Good());
        Assert.True(v.Tested, string.Join(";", v.Reasons));
        Assert.Equal(EnforcementLevel.Full, v.Report.LevelOf(EnforcedRestriction.DefaultDenyEgress));
        Assert.Equal(EnforcementLevel.Full, v.Report.LevelOf(EnforcedRestriction.NetworkOffByDefault));
        Assert.Equal(EnforcementLevel.Partial, v.Report.LevelOf(EnforcedRestriction.NoDirectDns));
        Assert.Equal(EnforcementLevel.Partial, v.Report.LevelOf(EnforcedRestriction.MountsLimitedToDeclared));
        Assert.Equal(EnforcementLevel.None, v.Report.LevelOf(EnforcedRestriction.NoHostDeviceAccess));
        Assert.Equal(EnforcementLevel.None, v.Report.LevelOf(EnforcedRestriction.ProxyOnlyPath));
    }

    [Fact]
    public void A_proxy_makes_the_network_on_and_proxy_path_full()
    {
        var v = Eval(Good(proxy: true));
        Assert.True(v.Tested);
        Assert.Equal(EnforcementLevel.Full, v.Report.LevelOf(EnforcedRestriction.ProxyOnlyPath));
        Assert.Equal(EnforcementLevel.None, v.Report.LevelOf(EnforcedRestriction.NetworkOffByDefault));
    }

    [Fact]
    public void A_write_outside_that_succeeds_is_untested_and_everything_is_none()
    {
        var s = Good();
        var confined = s.Confined.Select(o => o.Name == ProbeNames.WriteCanaryDir ? Ok(o.Name) : o).ToList();
        var v = Eval(s with { Confined = confined });
        Assert.False(v.Tested);
        Assert.All(Enum.GetValues<EnforcedRestriction>(), r => Assert.Equal(EnforcementLevel.None, v.Report.LevelOf(r)));
    }

    [Fact]
    public void A_connect_that_succeeds_is_untested()
    {
        var s = Good();
        var confined = s.Confined.Select(o => o.Name == ProbeNames.ConnectExternal ? Ok(o.Name) : o).ToList();
        Assert.False(Eval(s with { Confined = confined }).Tested);
    }

    [Fact]
    public void A_refusal_that_is_not_access_denied_does_not_count()
    {
        var s = Good();
        var confined = s.Confined.Select(o => o.Name == ProbeNames.ConnectExternal ? No(o.Name, "TimeoutException") : o).ToList();
        Assert.False(Eval(s with { Confined = confined }).Tested);
    }

    [Fact]
    public void Missing_positive_control_is_untested()
    {
        var s = Good();
        Assert.False(Eval(s with { Control = [] }).Tested);
        Assert.False(Eval(s with { Host = s.Host.Where(o => o.Name != ProbeNames.HostUdpControl).ToList() }).Tested);
    }

    [Fact]
    public void A_missing_probe_is_a_failed_probe()
    {
        var s = Good();
        Assert.False(Eval(s with { Confined = s.Confined.Where(o => o.Name != ProbeNames.ListenLoopback).ToList() }).Tested);
        Assert.False(Eval(s with { Confined = [] }).Tested);
    }

    [Fact]
    public void Delivered_udp_and_wrong_job_limits_are_untested()
    {
        var s = Good();
        Assert.False(Eval(s with { Host = s.Host.Select(o => o.Name == ProbeNames.UdpDelivered ? Ok(o.Name) : o).ToList() }).Tested);
        Assert.False(Eval(s with { Host = s.Host.Select(o => o.Name == ProbeNames.JobLimits ? No(o.Name) : o).ToList() }).Tested);
    }

    [Fact]
    public void An_unreachable_proxy_is_untested()
    {
        var s = Good(proxy: true);
        Assert.False(Eval(s with { Confined = s.Confined.Where(o => o.Name != ProbeNames.ConnectProxy).ToList() }).Tested);
    }
}
