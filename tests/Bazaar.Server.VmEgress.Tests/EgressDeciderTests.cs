using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.VmEgress.Tests;

public class EgressDeciderTests
{
    private static readonly VmEgressOptions _options = new() { DeciderTimeout = TimeSpan.FromSeconds(5), DeciderHoldTimeout = TimeSpan.FromSeconds(10), DeciderHoldPoll = TimeSpan.FromSeconds(1) };

    private static EgressDeciderPipeline Pipe(IEgressDecider? decider, IEgressRequestTaintSource? taint = null, IEgressApprovalGate? gate = null, TimeProvider? time = null, VmEgressOptions? options = null) =>
        new(decider, taint ?? new FixedTaint(false), gate, options ?? _options, time ?? TimeProvider.System);

    private static ValueTask<EgressVerdict> Eval(EgressDeciderPipeline p) => p.EvaluateAsync("agent-1", "example.com", 80, "GET", "/p?token=abc", null, CancellationToken.None);

    private static DelegateDecider Returns(EgressDecision d) => new((_, _) => ValueTask.FromResult(d));

    [Fact]
    public async Task Explicit_allow_is_the_only_allow()
    {
        var v = await Eval(Pipe(Returns(EgressDecision.Allow)));

        Assert.True(v.Allowed);
        Assert.Equal(EgressDecisionReasons.Allowed, v.Reason);
    }

    [Fact]
    public async Task Deny_is_refused_with_its_reason()
    {
        var v = await Eval(Pipe(Returns(EgressDecision.Deny)));

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeniedByDecider, v.Reason);
    }

    [Fact]
    public async Task A_missing_decider_is_refused()
    {
        var v = await Eval(Pipe(null));

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.NoDecider, v.Reason);
    }

    [Fact]
    public async Task A_missing_taint_source_is_refused_and_the_decider_is_not_asked()
    {
        var decider = Returns(EgressDecision.Allow);
        var p = new EgressDeciderPipeline(decider, null, null, _options, TimeProvider.System);

        var v = await Eval(p);

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderFault, v.Reason);
        Assert.Equal(0, decider.Calls);
    }

    [Fact]
    public async Task A_taint_source_that_throws_is_refused_and_the_decider_is_not_asked()
    {
        var decider = Returns(EgressDecision.Allow);

        var v = await Eval(Pipe(decider, new ThrowingTaint()));

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderFault, v.Reason);
        Assert.Equal(0, decider.Calls);
    }

    [Fact]
    public async Task A_decider_that_throws_is_refused_even_when_it_throws_synchronously()
    {
        var sync = new DelegateDecider((_, _) => throw new InvalidOperationException("boom"));
        var async = new DelegateDecider(async (_, _) =>
        {
            await Task.Yield();
            throw new InvalidOperationException("boom");
        });

        Assert.Equal(EgressDecisionReasons.DeciderFault, (await Eval(Pipe(sync))).Reason);
        Assert.Equal(EgressDecisionReasons.DeciderFault, (await Eval(Pipe(async))).Reason);
    }

    [Fact]
    public async Task An_answer_outside_the_enum_is_refused()
    {
        var v = await Eval(Pipe(Returns((EgressDecision)99)));

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderFault, v.Reason);
        Assert.False((await Eval(Pipe(Returns(default)))).Allowed);
    }

    [Fact]
    public async Task A_decider_that_never_returns_is_refused_at_the_timer_even_if_it_ignores_its_token()
    {
        var time = new FakeTimeProvider();
        var never = new DelegateDecider((_, _) => new ValueTask<EgressDecision>(new TaskCompletionSource<EgressDecision>().Task));
        var pending = Eval(Pipe(never, time: time)).AsTask();

        await Task.Yield();
        Assert.False(pending.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(4.9));
        Assert.False(pending.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.2));
        var v = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderTimeout, v.Reason);
    }

    [Fact]
    public async Task A_cooperative_decider_is_cancelled_at_the_timer()
    {
        var time = new FakeTimeProvider();
        var cancelled = new TaskCompletionSource();
        var decider = new DelegateDecider(async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }

            return EgressDecision.Allow;
        });
        var pending = Eval(Pipe(decider, time: time)).AsTask();

        await Task.Yield();
        time.Advance(TimeSpan.FromSeconds(6));
        var v = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(EgressDecisionReasons.DeciderTimeout, v.Reason);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_late_allow_after_the_timer_never_turns_into_an_allow()
    {
        var time = new FakeTimeProvider();
        var release = new TaskCompletionSource<EgressDecision>();
        var pending = Eval(Pipe(new DelegateDecider((_, _) => new ValueTask<EgressDecision>(release.Task)), time: time)).AsTask();

        await Task.Yield();
        time.Advance(TimeSpan.FromSeconds(6));
        var v = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        release.SetResult(EgressDecision.Allow);

        Assert.False(v.Allowed);
    }

    [Fact]
    public async Task The_decider_sees_taint_agent_host_and_method_but_the_audit_digest_hides_the_path()
    {
        var decider = Returns(EgressDecision.Allow);

        var v = await Eval(Pipe(decider, new FixedTaint(true)));

        var seen = Assert.Single(decider.Seen);
        Assert.True(seen.HardTainted);
        Assert.Equal("agent-1", seen.AgentId);
        Assert.Equal("example.com", seen.SniOrHost);
        Assert.Equal("/p?token=abc", seen.PathAndQuery);
        Assert.DoesNotContain("token", v.Digest, StringComparison.Ordinal);
        Assert.Equal(16, v.Digest.Length);
    }

    [Fact]
    public async Task A_hold_under_hard_taint_is_an_immediate_deny_and_files_nothing()
    {
        var gate = new ScriptedGate(_ => EgressApprovalState.Approved);

        var v = await Eval(Pipe(Returns(EgressDecision.Hold), new FixedTaint(true), gate));

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeniedByDecider, v.Reason);
        Assert.Equal(0, gate.Calls);
    }

    [Fact]
    public async Task A_hold_files_one_approval_for_exactly_this_destination_and_passes_when_approved()
    {
        var time = new FakeTimeProvider();
        var gate = new ScriptedGate(n => n < 3 ? EgressApprovalState.Pending : EgressApprovalState.Approved);
        var pending = Eval(Pipe(Returns(EgressDecision.Hold), gate: gate, time: time)).AsTask();

        for (var i = 0; i < 5 && !pending.IsCompleted; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var v = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(v.Allowed);
        Assert.Equal(3, gate.Calls);
        Assert.All(gate.Additions, a => Assert.Equal(["example.com:80"], a));
    }

    [Fact]
    public async Task A_hold_that_is_never_approved_expires_as_a_deny()
    {
        var time = new FakeTimeProvider();
        var gate = new ScriptedGate(_ => EgressApprovalState.Pending);
        var pending = Eval(Pipe(Returns(EgressDecision.Hold), gate: gate, time: time)).AsTask();

        for (var i = 0; i < 15 && !pending.IsCompleted; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var v = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.HoldExpired, v.Reason);
    }

    [Fact]
    public async Task A_refused_or_failing_gate_is_a_deny()
    {
        var denied = await Eval(Pipe(Returns(EgressDecision.Hold), gate: new ScriptedGate(_ => EgressApprovalState.Denied)));
        var failing = await Eval(Pipe(Returns(EgressDecision.Hold), gate: new ThrowingGate()));
        var none = await Eval(Pipe(Returns(EgressDecision.Hold), gate: null));

        Assert.Equal(EgressDecisionReasons.DeniedByDecider, denied.Reason);
        Assert.Equal(EgressDecisionReasons.DeciderFault, failing.Reason);
        Assert.Equal(EgressDecisionReasons.DeciderFault, none.Reason);
        Assert.False(denied.Allowed || failing.Allowed || none.Allowed);
    }

    [Fact]
    public async Task The_callers_own_cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var p = Pipe(new DelegateDecider(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return EgressDecision.Allow;
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await p.EvaluateAsync("a", "example.com", 80, null, null, null, cts.Token));
    }

    [Fact]
    public async Task At_ten_times_the_connection_cap_every_non_allow_is_refused_and_nothing_hangs()
    {
        // The proxy serves 64 connections per agent; run 10x that at once with a mix of answers, a hanging decider and a failing one.
        var options = new VmEgressOptions { DeciderTimeout = TimeSpan.FromMilliseconds(100) };
        var decider = new DelegateDecider(async (r, ct) =>
        {
            var n = int.Parse(r.PathAndQuery!.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
            switch (n % 5)
            {
                case 0:
                    return EgressDecision.Allow;
                case 1:
                    return EgressDecision.Deny;
                case 2:
                    return EgressDecision.Hold;
                case 3:
                    await new TaskCompletionSource().Task;
                    return EgressDecision.Allow;
                default:
                    await Task.Yield();
                    throw new InvalidOperationException("boom");
            }
        });
        var p = new EgressDeciderPipeline(decider, new FixedTaint(true), null, options, TimeProvider.System);
        var sw = Stopwatch.StartNew();

        var results = await Task.WhenAll(Enumerable.Range(0, 640).Select(i => Task.Run(async () => (i, V: await p.EvaluateAsync("a", "example.com", 80, "GET", "/" + i, null, CancellationToken.None)))));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        foreach (var (i, v) in results)
        {
            Assert.Equal(i % 5 == 0, v.Allowed);
        }

        Assert.All(results.Where(r => r.i % 5 == 3), r => Assert.Equal(EgressDecisionReasons.DeciderTimeout, r.V.Reason));
        Assert.All(results.Where(r => r.i % 5 == 4), r => Assert.Equal(EgressDecisionReasons.DeciderFault, r.V.Reason));
        Assert.All(results.Where(r => r.i % 5 == 2), r => Assert.Equal(EgressDecisionReasons.DeniedByDecider, r.V.Reason));
    }

    private sealed class LeaseLookup(string? id, bool fail = false) : IHostScopedCredentialSource
    {
        public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsAsync(string agentId, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<ResolvedInjection>>([]);

        public ValueTask<IReadOnlyList<ResolvedInjection>> GetInjectionsForHostAsync(string agentId, string host, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<ResolvedInjection>>([]);

        public ValueTask<string?> FindLeaseIdAsync(string agentId, string host, CancellationToken ct) => fail ? throw new InvalidOperationException("store down") : ValueTask.FromResult(id);
    }

    [Fact]
    public async Task The_decider_is_told_which_lease_the_request_would_use()
    {
        var decider = Returns(EgressDecision.Allow);
        var p = new EgressDeciderPipeline(decider, new FixedTaint(false), null, _options, TimeProvider.System, leases: new LeaseLookup("lease-9"));

        Assert.True((await Eval(p)).Allowed);

        Assert.Equal("lease-9", Assert.Single(decider.Seen).LeaseId);
    }

    [Fact]
    public async Task A_failing_lease_lookup_refuses_the_request_and_never_asks_the_decider()
    {
        var decider = Returns(EgressDecision.Allow);
        var p = new EgressDeciderPipeline(decider, new FixedTaint(false), null, _options, TimeProvider.System, leases: new LeaseLookup(null, fail: true));

        var v = await Eval(p);

        Assert.False(v.Allowed);
        Assert.Equal(EgressDecisionReasons.DeciderFault, v.Reason);
        Assert.Equal(0, decider.Calls);
    }

    // End to end through the proxy.

    private static async Task<(string Text, ProxyRig Rig)> GetAsync(EgressDeciderPipeline pipe, string[]? allow = null, string host = "example.com")
    {
        var rig = ProxyRig.Build(false, allow ?? ["example.com"], r => r.Answer("example.com", ["8.8.8.8"]).Answer("other.test", ["8.8.4.4"]), decider: pipe);
        using var client = await RawClient.ConnectAsync(rig.Endpoint);
        await client.SendAsync($"GET http://{host}/x HTTP/1.1\r\nHost: {host}\r\n\r\n");
        var (text, _) = await client.ReadToEndAsync(TimeSpan.FromSeconds(5));
        return (text, rig);
    }

    [Fact]
    public async Task A_denying_decider_gives_403_audits_the_reason_and_never_reaches_the_upstream()
    {
        var (text, rig) = await GetAsync(Pipe(Returns(EgressDecision.Deny)));
        await using var _ = rig;

        Assert.Contains("403", text, StringComparison.Ordinal);
        Assert.Empty(rig.Upstream.Heads);
        Assert.Empty(rig.Connector.Requested);
        Assert.Equal(0, rig.Resolver.Calls);
        var row = Assert.Single(rig.Audit.OfKind(EgressAuditor.DenyKind)).Payload;
        Assert.Contains("denied_by_decider", row, StringComparison.Ordinal);
        Assert.Contains("\"digest\"", row, StringComparison.Ordinal);
        Assert.DoesNotContain("/x", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_decider_that_never_returns_is_refused_at_the_timer_through_the_proxy()
    {
        var options = new VmEgressOptions { DeciderTimeout = TimeSpan.FromMilliseconds(200) };
        var never = new DelegateDecider((_, _) => new ValueTask<EgressDecision>(new TaskCompletionSource<EgressDecision>().Task));

        var (text, rig) = await GetAsync(Pipe(never, options: options));
        await using var _ = rig;

        Assert.Contains("403", text, StringComparison.Ordinal);
        Assert.Empty(rig.Upstream.Heads);
        Assert.Contains("decider_timeout", Assert.Single(rig.Audit.OfKind(EgressAuditor.DenyKind)).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shipped_default_with_no_decider_refuses_everything()
    {
        var (text, rig) = await GetAsync(Pipe(null));
        await using var _ = rig;

        Assert.Contains("403", text, StringComparison.Ordinal);
        Assert.Contains("no_decider", Assert.Single(rig.Audit.OfKind(EgressAuditor.DenyKind)).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_allowing_decider_passes_an_allowlisted_name_and_audits_the_reason()
    {
        var decider = Returns(EgressDecision.Allow);
        var (text, rig) = await GetAsync(Pipe(decider));
        await using var _ = rig;

        Assert.Contains("200 OK", text, StringComparison.Ordinal);
        Assert.Equal(1, decider.Calls);
        var row = Assert.Single(rig.Audit.OfKind(EgressAuditor.AllowKind)).Payload;
        Assert.Contains("\"reason\":\"allowed\"", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_decider_cannot_widen_the_list_and_is_not_even_asked_about_a_refused_destination()
    {
        var decider = Returns(EgressDecision.Allow);
        var (text, rig) = await GetAsync(Pipe(decider), host: "other.test");
        await using var _ = rig;

        Assert.Contains("403", text, StringComparison.Ordinal);
        Assert.Equal(0, decider.Calls);
        Assert.Contains("not-allowlisted", Assert.Single(rig.Audit.OfKind(EgressAuditor.DenyKind)).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connect_tunnel_is_decided_too_and_a_hold_under_hard_taint_is_refused_at_once()
    {
        var decider = Returns(EgressDecision.Hold);
        var gate = new ScriptedGate(_ => EgressApprovalState.Approved);
        await using var rig = ProxyRig.Build(true, ["example.com"], r => r.Answer("example.com", ["8.8.8.8"]), decider: Pipe(decider, new FixedTaint(true), gate));
        using var client = await RawClient.ConnectAsync(rig.Endpoint);

        await client.SendAsync("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n");
        var (text, _) = await client.ReadToEndAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("403", text, StringComparison.Ordinal);
        Assert.DoesNotContain("200 Connection Established", text, StringComparison.Ordinal);
        Assert.Equal(0, gate.Calls);
        Assert.Empty(rig.Connector.Requested);
        Assert.Null(Assert.Single(decider.Seen).Method);
    }

    private sealed class ThrowingTaint : IEgressRequestTaintSource
    {
        public ValueTask<bool> IsHardTaintedAsync(string agentId, CancellationToken ct) => throw new InvalidOperationException("no reader");
    }

    private sealed class ThrowingGate : IEgressApprovalGate
    {
        public Task<EgressApprovalState> RequestGrowthAsync(string agentId, IReadOnlyList<string> additions, int tier, CancellationToken ct = default) =>
            throw new InvalidOperationException("gate down");
    }
}
