using System.Text.Json;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.Tests.Agents.Turns.Tools;

/// <summary>The dispatcher's hook stages (doc 80 section 6.4a): tighten-only, Modify re-checked by the probe, results withheld on a fault.</summary>
public class ToolDispatcherHookTests
{
    private static readonly Guid _agentId = Guid.Parse("0196a6f0-0000-7000-8000-000000000501");
    private static readonly Guid _sessionId = Guid.Parse("0196a6f0-0000-7000-8000-000000000503");
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly PolicyDecision _allow = new(PolicyOutcome.Allow, PolicyReason.Autonomous);

    private static ToolDispatchRequest Request(string args = """{"text":"hello world"}""") =>
        new(_agentId, Guid.NewGuid(), _sessionId, TurnRole.Actor, new ModelToolCall("c1", "gc.post", args), false);

    private static (ToolDispatcher Dispatcher, FakeAuditLog Audit, FakeTool Tool, FakePolicyEngine Policy, List<string> Ran) Build(
        IToolHookChain? chain, PolicyDecision? decision = null, Func<JsonElement, Task<string>>? run = null)
    {
        var ran = new List<string>();
        var tool = new FakeTool(args => { ran.Add(args.GetRawText()); return run is null ? Task.FromResult("""{"ok":true}""") : run(args); });
        var audit = new FakeAuditLog();
        var policy = new FakePolicyEngine(decision ?? _allow);
        var d = new ToolDispatcher(new FakeToolRegistry(("gc.post", tool)), policy, new FakeSessionTaintStore(SessionTaint.Clean),
            new FakeInFlightCallStore(), audit, new FixedClock(_now), hooks: chain);
        return (d, audit, tool, policy, ran);
    }

    private static ToolHookChain Chain(IEnumerable<IPreToolHook>? pre = null, IEnumerable<IPostToolHook>? post = null, ToolHookConfig? cfg = null) =>
        new(pre ?? [], post ?? [], new StaticToolHookConfigSource(cfg ?? ToolHookConfig.Default));

    private sealed class Pre(string id, HookTier tier, Func<HookCallContext, HookDecision> run) : IPreToolHook
    {
        public string Id => id;

        public HookTier Tier => tier;

        public ValueTask<HookDecision> OnCallAsync(HookCallContext context, CancellationToken cancellationToken) => ValueTask.FromResult(run(context));
    }

    private sealed class Post(string id, Func<HookResultContext, HookDecision> run) : IPostToolHook
    {
        public string Id => id;

        public HookTier Tier => HookTier.Platform;

        public ValueTask<HookDecision> OnResultAsync(HookResultContext context, CancellationToken cancellationToken) => ValueTask.FromResult(run(context));
    }

    [Fact]
    public async Task Without_a_chain_the_dispatcher_behaves_as_before()
    {
        var (d, _, tool, _, _) = Build(chain: null);
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Executed, result.Outcome);
        Assert.Equal(1, tool.RunCount);
    }

    [Fact]
    public async Task A_hook_deny_refuses_the_call_with_a_typed_denial_and_an_audit_record()
    {
        var chain = Chain([new Pre("blocker", HookTier.Platform, _ => HookDecision.Deny("nope"))]);
        var (d, audit, tool, _, _) = Build(chain);

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Equal("hook:blocker:nope", result.Reason);
        Assert.Equal("HookDenied", result.Denial!.Reason);
        Assert.False(result.Denial.CanRequestApproval);
        Assert.Equal(0, tool.RunCount);
        Assert.Contains("hook:blocker:nope", Assert.Single(audit.Entries).Payload);
    }

    [Fact]
    public async Task A_hook_ask_holds_the_call_for_approval()
    {
        var chain = Chain([new Pre("asker", HookTier.Company, _ => HookDecision.Ask("check"))]);
        var (d, _, tool, _, _) = Build(chain);

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolDispatchOutcome.PendingApproval, result.Outcome);
        Assert.Equal("HookAsk", result.Denial!.Reason);
        Assert.True(result.Denial.CanRequestApproval);
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task A_hook_allow_cannot_loosen_a_policy_approval_requirement_but_a_hook_deny_pre_empts_it()
    {
        var needsApproval = new PolicyDecision(PolicyOutcome.RequireApproval, PolicyReason.OwnerApprovalRequired);
        var (d1, _, t1, _, _) = Build(Chain([new Pre("ok", HookTier.Platform, _ => HookDecision.Allowed)]), needsApproval);
        Assert.Equal(ToolDispatchOutcome.PendingApproval, (await d1.InvokeAsync(Request(), CancellationToken.None)).Outcome);
        Assert.Equal(0, t1.RunCount);

        var (d2, _, _, _, _) = Build(Chain([new Pre("no", HookTier.Platform, _ => HookDecision.Deny("x"))]), needsApproval);
        Assert.Equal(ToolDispatchOutcome.Denied, (await d2.InvokeAsync(Request(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_policy_deny_stays_a_deny_and_the_chain_is_not_consulted()
    {
        var hook = new Pre("h", HookTier.Platform, _ => HookDecision.Allowed);
        var seen = 0;
        var counting = new Pre("c", HookTier.Platform, c => { seen++; return HookDecision.Allowed; });
        var (d, _, _, _, _) = Build(Chain([hook, counting]), new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied));
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Equal(0, seen);
    }

    [Fact]
    public async Task A_narrowing_modify_runs_the_tool_with_the_new_arguments_after_the_probe_agrees()
    {
        var chain = Chain([new Pre("trim", HookTier.Company, c => c.Arguments.GetProperty("text").GetString() == "hello world"
            ? HookDecision.Narrow("trim", JsonElement.Parse("""{"text":"hello"}""")) : HookDecision.Allowed)]);
        var (d, audit, tool, policy, ran) = Build(chain);
        policy.ProbeWith = _ => _allow;

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        Assert.Equal(ToolDispatchOutcome.Executed, result.Outcome);
        Assert.Equal("""{"text":"hello"}""", Assert.Single(ran));
        var probed = Assert.Single(policy.Probed);
        Assert.Equal("""{"text":"hello"}""", probed.Args.GetRawText());
        Assert.Single(policy.Seen);   // Evaluate (the counting call) ran once, on the original.
        Assert.Contains("hook_modified:trim", Assert.Single(audit.Entries).Payload);
    }

    [Fact]
    public async Task A_modify_the_probe_refuses_is_refused_and_one_it_gates_waits_for_approval()
    {
        var chain = () => Chain([new Pre("trim", HookTier.Company, c => c.Arguments.GetProperty("text").GetString() == "hello world"
            ? HookDecision.Narrow("trim", JsonElement.Parse("""{"text":"hello"}""")) : HookDecision.Allowed)]);

        var (d1, _, t1, p1, _) = Build(chain());
        p1.ProbeWith = _ => new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied);
        Assert.Equal(ToolDispatchOutcome.Denied, (await d1.InvokeAsync(Request(), CancellationToken.None)).Outcome);
        Assert.Equal(0, t1.RunCount);

        var (d2, _, t2, p2, _) = Build(chain());
        p2.ProbeWith = _ => new PolicyDecision(PolicyOutcome.RequireApproval, PolicyReason.OwnerApprovalRequired);
        Assert.Equal(ToolDispatchOutcome.PendingApproval, (await d2.InvokeAsync(Request(), CancellationToken.None)).Outcome);
        Assert.Equal(0, t2.RunCount);
    }

    [Fact]
    public async Task A_modify_with_an_engine_that_cannot_probe_fails_closed()
    {
        var chain = Chain([new Pre("trim", HookTier.Company, c => c.Arguments.GetProperty("text").GetString() == "hello world"
            ? HookDecision.Narrow("trim", JsonElement.Parse("""{"text":"hello"}""")) : HookDecision.Allowed)]);
        var (d, _, tool, _, _) = Build(chain);   // ProbeWith unset: Probe throws
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Equal("hook_modify_unverified", result.Reason);
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task A_widening_modify_never_reaches_the_tool()
    {
        var chain = Chain([new Pre("wide", HookTier.Company, _ => HookDecision.Narrow("w", JsonElement.Parse("""{"text":"hello world and a lot more"}""")))]);
        var (d, _, tool, _, _) = Build(chain);
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task A_faulting_chain_denies_the_call()
    {
        var (d, _, tool, _, _) = Build(new ThrowingChain());
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal(ToolDispatchOutcome.Denied, result.Outcome);
        Assert.Equal(0, tool.RunCount);
    }

    [Fact]
    public async Task An_after_hook_can_redact_and_a_failing_one_withholds_the_result()
    {
        var (d1, _, _, _, _) = Build(Chain(post: [new Post("redact", _ => HookDecision.Redact("cut", JsonElement.Parse("\"[x]\"")))]),
            run: _ => Task.FromResult("\"my secret password\""));
        Assert.Equal("\"[x]\"", (await d1.InvokeAsync(Request(), CancellationToken.None)).ResultJson);

        var (d2, audit, _, _, _) = Build(Chain(post: [new Post("leak", _ => HookDecision.Deny("leak"))]),
            run: _ => Task.FromResult("\"my secret password\""));
        var result = await d2.InvokeAsync(Request(), CancellationToken.None);
        Assert.Equal("""{"error":"tool failed"}""", result.ResultJson);
        Assert.DoesNotContain("secret", result.ResultJson);
        Assert.Contains("hook_withheld:leak", Assert.Single(audit.Entries).Payload);
    }

    [Fact]
    public async Task Redacting_a_result_does_not_lower_the_taint_the_real_result_raised()
    {
        var hard = new SessionTaint(TaintState.Hard, [new TaintSource(Guid.NewGuid(), ContentTrust.External, TaintState.Hard)]);
        var tool = new FakeTool(_ => Task.FromResult("\"long external text from the web\""));
        var store = new FakeSessionTaintStore(SessionTaint.Clean);
        var policy = new FakePolicyEngine(_allow) { AfterResult = (_, _) => hard };
        var chain = Chain(post: [new Post("redact", _ => HookDecision.Redact("cut", JsonElement.Parse("\"[x]\"")))]);
        var d = new ToolDispatcher(new FakeToolRegistry(("gc.post", tool)), policy, store, new FakeInFlightCallStore(), new FakeAuditLog(), new FixedClock(_now), hooks: chain);

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        Assert.Equal("\"[x]\"", result.ResultJson);
        Assert.Equal(TaintState.Hard, Assert.Single(store.Saved).Taint.State);
    }

    [Fact]
    public async Task A_hook_ask_carries_the_card_note_and_the_hash_of_the_arguments_that_would_run()
    {
        var chain = Chain([new Pre("asker", HookTier.Company, _ => HookDecision.Ask("check the recipient"))]);
        var (d, _, _, _, _) = Build(chain);

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        Assert.Equal("Tool hook 'asker' (company tier) asks for your approval: check the recipient", result.ApprovalNote);
        var expected = Convert.ToHexStringLower(DispatchHash.Compute("gc.post", null, JsonElement.Parse("""{"text":"hello world"}"""), []));
        Assert.Equal(expected, result.ApprovalArgsHash);
    }

    [Fact]
    public async Task An_ask_after_a_narrowing_is_bound_to_the_narrowed_arguments_so_an_approval_for_the_original_is_void()
    {
        var chain = Chain([
            new Pre("trim", HookTier.Platform, c => c.Arguments.GetProperty("text").GetString() == "hello world"
                ? HookDecision.Narrow("trim", JsonElement.Parse("""{"text":"hello"}""")) : HookDecision.Allowed),
            new Pre("asker", HookTier.Company, _ => HookDecision.Ask("look"))]);
        var (d, _, tool, policy, _) = Build(chain);
        policy.ProbeWith = _ => _allow;

        var result = await d.InvokeAsync(Request(), CancellationToken.None);

        var narrowed = Convert.ToHexStringLower(DispatchHash.Compute("gc.post", null, JsonElement.Parse("""{"text":"hello"}"""), []));
        var original = Convert.ToHexStringLower(DispatchHash.Compute("gc.post", null, JsonElement.Parse("""{"text":"hello world"}"""), []));
        Assert.Equal(ToolDispatchOutcome.PendingApproval, result.Outcome);
        Assert.Equal(narrowed, result.ApprovalArgsHash);
        Assert.NotEqual(original, result.ApprovalArgsHash);
        Assert.Equal(0, tool.RunCount);
        Assert.Equal("""{"text":"hello"}""", Assert.Single(policy.Probed).Args.GetRawText());
    }

    [Fact]
    public async Task A_policy_approval_requirement_also_carries_the_hash()
    {
        var needs = new PolicyDecision(PolicyOutcome.RequireApproval, PolicyReason.OwnerApprovalRequired);
        var (d, _, _, _, _) = Build(Chain(), needs);
        var result = await d.InvokeAsync(Request(), CancellationToken.None);
        Assert.NotNull(result.ApprovalArgsHash);
        Assert.Null(result.ApprovalNote);
    }

    [Fact]
    public async Task Ten_times_the_parallel_load_keeps_every_decision_independent()
    {
        var chain = Chain([new Pre("odd", HookTier.Platform, c => c.Arguments.GetProperty("n").GetInt32() % 2 == 1 ? HookDecision.Deny("odd") : HookDecision.Allowed)]);
        var (d, _, tool, _, _) = Build(chain);
        var results = await Task.WhenAll(Enumerable.Range(0, 5000).Select(i => Task.Run(() =>
            d.InvokeAsync(new ToolDispatchRequest(_agentId, Guid.NewGuid(), _sessionId, TurnRole.Actor, new ModelToolCall($"c{i}", "gc.post", $$"""{"n":{{i}}}"""), true), CancellationToken.None))));
        Assert.Equal(2500, results.Count(r => r.Outcome == ToolDispatchOutcome.Executed));
        Assert.Equal(2500, results.Count(r => r.Outcome == ToolDispatchOutcome.Denied));
    }

    private sealed class ThrowingChain : IToolHookChain
    {
        public ValueTask<HookCallOutcome> EvaluateCallAsync(HookCallContext context, CancellationToken cancellationToken) => throw new InvalidOperationException();

        public ValueTask<HookResultOutcome> EvaluateResultAsync(HookResultContext context, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
