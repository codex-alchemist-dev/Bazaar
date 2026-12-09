using Bazaar.Server.Security.Policy;

namespace Bazaar.Server.ToolHooks.Tests;

public class ToolHookChainTests
{
    private static ValueTask<HookDecision> V(HookDecision d) => ValueTask.FromResult(d);

    [Fact]
    public async Task With_no_hooks_and_no_rules_the_call_is_allowed_unchanged()
    {
        var outcome = await T.Chain().EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(HookCallOutcome.Allowed, outcome);
    }

    [Fact]
    public async Task A_lower_tier_allow_never_overrides_a_higher_tier_deny()
    {
        var platform = new FuncPreHook("p", HookTier.Platform, _ => V(HookDecision.Deny("no")));
        var agent = new FuncPreHook("a", HookTier.Agent, _ => V(HookDecision.Allowed));
        var outcome = await T.Chain([agent, platform]).EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
        Assert.Equal("p", outcome.HookId);
        Assert.Equal(0, agent.Calls);
    }

    [Fact]
    public async Task Tiers_run_platform_then_company_then_agent_whatever_the_registration_order()
    {
        var order = new List<string>();
        FuncPreHook H(string id, HookTier tier) => new(id, tier, _ => { lock (order) { order.Add(id); } return V(HookDecision.Allowed); });
        await T.Chain([H("agent", HookTier.Agent), H("company", HookTier.Company), H("platform", HookTier.Platform), H("platform2", HookTier.Platform)])
            .EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(["platform", "platform2", "company", "agent"], order);
    }

    [Fact]
    public async Task An_allow_hook_cannot_turn_a_policy_deny_into_anything_but_a_deny()
    {
        var hook = new FuncPreHook("h", HookTier.Platform, _ => V(HookDecision.Allowed));
        var denied = new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied);
        var outcome = await T.Chain([hook]).EvaluateCallAsync(T.Call(policy: denied), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
        Assert.Equal(0, hook.Calls);
    }

    [Fact]
    public async Task Ask_is_reported_with_the_hooks_reason_and_a_later_allow_does_not_remove_it()
    {
        var ask = new FuncPreHook("ask", HookTier.Platform, _ => V(HookDecision.Ask("look at this")));
        var allow = new FuncPreHook("allow", HookTier.Company, _ => V(HookDecision.Allowed));
        var outcome = await T.Chain([ask, allow]).EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(HookVerdict.Ask, outcome.Verdict);
        Assert.Equal("look at this", outcome.Reason);
        Assert.Equal(HookTier.Platform, outcome.Tier);
    }

    [Fact]
    public async Task A_deny_after_an_ask_wins()
    {
        var ask = new FuncPreHook("ask", HookTier.Platform, _ => V(HookDecision.Ask("a")));
        var deny = new FuncPreHook("deny", HookTier.Agent, _ => V(HookDecision.Deny("d")));
        var outcome = await T.Chain([ask, deny]).EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
    }

    [Fact]
    public async Task A_note_changes_nothing_but_is_counted()
    {
        var chain = T.Chain([new FuncPreHook("critic", HookTier.Platform, _ => V(HookDecision.Note("odd")))]);
        var outcome = await chain.EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal(HookVerdict.Allow, outcome.Verdict);
        Assert.Equal(1, chain.Metrics.Count("critic", HookVerdict.Note));
    }

    [Fact]
    public async Task A_throwing_a_timing_out_and_a_null_hook_each_deny()
    {
        var thrower = new FuncPreHook("throws", HookTier.Platform, _ => throw new InvalidOperationException("boom secret"));
        var hang = new FuncPreHook("hangs", HookTier.Platform, async _ => { await Task.Delay(Timeout.Infinite); return HookDecision.Allowed; });
        var nulls = new FuncPreHook("null", HookTier.Platform, _ => ValueTask.FromResult<HookDecision>(null!));
        var cfg = T.Cfg(timeoutMs: 100);

        var a = await T.Chain([thrower], config: cfg).EvaluateCallAsync(T.Call(), CancellationToken.None);
        var b = await T.Chain([hang], config: cfg).EvaluateCallAsync(T.Call(), CancellationToken.None);
        var c = await T.Chain([nulls], config: cfg).EvaluateCallAsync(T.Call(), CancellationToken.None);

        Assert.All([a, b, c], o => Assert.Equal(HookVerdict.Deny, o.Verdict));
        Assert.Equal("hook_fault:InvalidOperationException", a.Reason);
        Assert.DoesNotContain("secret", a.Reason);
        Assert.Equal("hook_timeout", b.Reason);
        Assert.Equal("hook_null", c.Reason);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed_as_a_deny()
    {
        var hang = new FuncPreHook("hangs", HookTier.Platform, async _ => { await Task.Delay(Timeout.Infinite); return HookDecision.Allowed; });
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await T.Chain([hang], config: T.Cfg(timeoutMs: 30000)).EvaluateCallAsync(T.Call(), cts.Token));
    }

    [Fact]
    public void A_required_hook_that_is_not_loaded_fails_the_start()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => T.Chain(requirements: [new HookRequirement("doc15.value-labels", HookTier.Platform)]));
        Assert.Contains("doc15.value-labels", ex.Message);

        var present = new FuncPreHook("doc15.value-labels", HookTier.Platform, _ => V(HookDecision.Allowed));
        T.Chain([present], requirements: [new HookRequirement("doc15.value-labels", HookTier.Platform)]);
    }

    [Fact]
    public async Task A_hook_in_the_wrong_tier_does_not_satisfy_a_requirement()
    {
        var wrong = new FuncPreHook("h", HookTier.Agent, _ => V(HookDecision.Allowed));
        await Task.CompletedTask;
        Assert.Throws<InvalidOperationException>(() => T.Chain([wrong], requirements: [new HookRequirement("h", HookTier.Platform)]));
    }

    // ---- Modify

    [Fact]
    public async Task Modify_that_narrows_is_applied_and_every_hook_is_checked_again_on_the_new_arguments()
    {
        var narrow = new FuncPreHook("n", HookTier.Company, c => c.Arguments.GetProperty("text").GetString() == "hello world"
            ? V(HookDecision.Narrow("trim", T.Json("""{"text":"hello"}""")))
            : V(HookDecision.Allowed));
        var seen = new List<string>();
        var watcher = new FuncPreHook("w", HookTier.Platform, c => { lock (seen) { seen.Add(c.Arguments.GetProperty("text").GetString()!); } return V(HookDecision.Allowed); });

        var outcome = await T.Chain([narrow, watcher]).EvaluateCallAsync(T.Call(args: """{"text":"hello world"}"""), CancellationToken.None);

        Assert.Equal(HookVerdict.Allow, outcome.Verdict);
        Assert.Equal("""{"text":"hello"}""", outcome.ModifiedArguments!.Value.GetRawText());
        Assert.Equal(["hello world", "hello"], seen);
    }

    [Fact]
    public async Task A_verify_pass_deny_beats_a_modify()
    {
        // A platform hook that only objects to the narrowed text.
        var objects = new FuncPreHook("o", HookTier.Platform, c => c.Arguments.GetProperty("text").GetString() == "hello"
            ? V(HookDecision.Deny("hello is banned")) : V(HookDecision.Allowed));
        var narrow = new FuncPreHook("n", HookTier.Company, _ => V(HookDecision.Narrow("trim", T.Json("""{"text":"hello"}"""))));
        var outcome = await T.Chain([objects, narrow]).EvaluateCallAsync(T.Call(args: """{"text":"hello world"}"""), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
        Assert.Equal("o", outcome.HookId);
    }

    [Theory]
    [InlineData("""{"text":"hello world, and more"}""")]      // longer text
    [InlineData("""{"text":"hi","extra":1}""")]              // a new property
    [InlineData("""{"text":"other"}""")]                     // not a prefix
    [InlineData("""{"text":5}""")]                           // different kind
    public async Task Modify_that_widens_or_changes_is_a_deny(string modified)
    {
        var hook = new FuncPreHook("m", HookTier.Company, _ => V(HookDecision.Narrow("x", T.Json(modified))));
        var outcome = await T.Chain([hook]).EvaluateCallAsync(T.Call(args: """{"text":"hello world"}"""), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
        Assert.Equal("modify_not_narrowing", outcome.Reason);
    }

    [Fact]
    public async Task Modify_without_arguments_is_a_deny()
    {
        var hook = new FuncPreHook("m", HookTier.Company, _ => V(new HookDecision(HookVerdict.Modify, "x")));
        var outcome = await T.Chain([hook]).EvaluateCallAsync(T.Call(), CancellationToken.None);
        Assert.Equal("modify_without_arguments", outcome.Reason);
    }

    [Fact]
    public async Task A_hook_that_modifies_again_on_the_verify_pass_is_unstable_and_denied()
    {
        var shrinking = new FuncPreHook("s", HookTier.Company, c =>
        {
            var text = c.Arguments.GetProperty("text").GetString()!;
            return V(HookDecision.Narrow("shrink", T.Json($$"""{"text":"{{text[..^1]}}"}""")));
        });
        var outcome = await T.Chain([shrinking]).EvaluateCallAsync(T.Call(args: """{"text":"abc"}"""), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
        Assert.Equal("modify_unstable", outcome.Reason);
    }

    [Theory]
    [InlineData("""{"a":[1,2,3,4]}""", """{"a":[1,3]}""", true)]
    [InlineData("""{"a":[1,2,3,4]}""", """{"a":[3,1]}""", false)]
    [InlineData("""{"n":10}""", """{"n":3}""", true)]
    [InlineData("""{"n":10}""", """{"n":11}""", false)]
    [InlineData("""{"n":10}""", """{"n":-1}""", false)]
    [InlineData("""{"f":true}""", """{"f":false}""", false)]
    [InlineData("""{"o":{"k":"abc"}}""", """{"o":{"k":"ab"}}""", true)]
    [InlineData("""{"o":{"k":"abc"}}""", """{"o":{"z":"ab"}}""", false)]
    public void Narrowing_rules(string original, string modified, bool expected) =>
        Assert.Equal(expected, ArgumentNarrowing.IsNarrowing(T.Json(original), T.Json(modified)));

    // ---- Rules and modes

    [Fact]
    public async Task Company_rules_deny_and_ask_and_an_allow_rule_grants_nothing_in_normal_mode()
    {
        var cfg = T.Cfg(rules: """[{"effect":"deny","tool":"mail.*"},{"effect":"ask","tool":"gc.post"},{"effect":"allow","tool":"*"}]""");
        var chain = T.Chain(config: cfg);
        Assert.Equal(HookVerdict.Deny, (await chain.EvaluateCallAsync(T.Call("mail.send"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Ask, (await chain.EvaluateCallAsync(T.Call("gc.post"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call("repo.read"), CancellationToken.None)).Verdict);
    }

    private static CapabilityRegistry Caps() => CapabilityRegistry.Create([
        T.Cap("repo.read", CapabilityClass.Read),
        T.Cap("gc.post", CapabilityClass.Post),
        T.Cap("repo.push", CapabilityClass.Push)]);

    [Fact]
    public async Task Plan_mode_runs_read_tools_only_and_denies_unknown_tools()
    {
        var chain = T.Chain(config: T.Cfg(ToolHookMode.Plan), caps: Caps());
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call("repo.read"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Deny, (await chain.EvaluateCallAsync(T.Call("gc.post"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Deny, (await chain.EvaluateCallAsync(T.Call("who.knows"), CancellationToken.None)).Verdict);
    }

    [Fact]
    public async Task Ask_all_mode_asks_for_everything_but_reads_and_listed_exceptions()
    {
        var cfg = T.Cfg(ToolHookMode.AskAll, """[{"effect":"allow","tool":"gc.post","args":{"/text":"ok*"}}]""");
        var chain = T.Chain(config: cfg, caps: Caps());
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call("repo.read"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Ask, (await chain.EvaluateCallAsync(T.Call("repo.push"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call("gc.post", """{"text":"ok then"}"""), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Ask, (await chain.EvaluateCallAsync(T.Call("gc.post", """{"text":"nope"}"""), CancellationToken.None)).Verdict);
    }

    [Fact]
    public async Task Ask_all_allow_rule_cannot_reach_an_action_the_policy_engine_denies()
    {
        var cfg = T.Cfg(ToolHookMode.AskAll, """[{"effect":"allow","tool":"*"}]""");
        var denied = new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied);
        var outcome = await T.Chain(config: cfg, caps: Caps()).EvaluateCallAsync(T.Call("repo.push", policy: denied), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
    }

    [Fact]
    public async Task A_deny_rule_beats_an_allow_rule_in_ask_all_mode()
    {
        var cfg = T.Cfg(ToolHookMode.AskAll, """[{"effect":"allow","tool":"*"},{"effect":"deny","tool":"repo.push"}]""");
        var outcome = await T.Chain(config: cfg, caps: Caps()).EvaluateCallAsync(T.Call("repo.push"), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, outcome.Verdict);
    }

    [Fact]
    public async Task An_agent_source_can_tighten_the_mode_but_never_loosen_it()
    {
        var tighter = new FixedAgentSource(new AgentToolHookConfig(ToolHookMode.Plan, []));
        var looser = new FixedAgentSource(new AgentToolHookConfig(ToolHookMode.Normal, []));

        var a = await T.Chain(config: T.Cfg(ToolHookMode.Normal), caps: Caps(), agents: [tighter]).EvaluateCallAsync(T.Call("gc.post"), CancellationToken.None);
        var b = await T.Chain(config: T.Cfg(ToolHookMode.Plan), caps: Caps(), agents: [looser]).EvaluateCallAsync(T.Call("gc.post"), CancellationToken.None);
        Assert.Equal(HookVerdict.Deny, a.Verdict);
        Assert.Equal(HookVerdict.Deny, b.Verdict);
    }

    [Fact]
    public async Task Agent_allow_rules_are_ignored_and_agent_deny_rules_apply()
    {
        var src = new FixedAgentSource(new AgentToolHookConfig(null, HookRule.ParseList("""[{"effect":"allow","tool":"*"},{"effect":"deny","tool":"gc.post"}]""")));
        var chain = T.Chain(config: T.Cfg(ToolHookMode.AskAll), caps: Caps(), agents: [src]);
        Assert.Equal(HookVerdict.Deny, (await chain.EvaluateCallAsync(T.Call("gc.post"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Ask, (await chain.EvaluateCallAsync(T.Call("repo.push"), CancellationToken.None)).Verdict);
    }

    [Fact]
    public async Task An_unreadable_config_source_fails_closed()
    {
        var chain = new ToolHookChain([], [], new ThrowingConfig(), null, () => Caps());
        Assert.Equal(HookVerdict.Ask, (await chain.EvaluateCallAsync(T.Call("repo.push"), CancellationToken.None)).Verdict);
        Assert.Equal(HookVerdict.Allow, (await chain.EvaluateCallAsync(T.Call("repo.read"), CancellationToken.None)).Verdict);
    }

    private sealed class ThrowingConfig : IToolHookConfigSource
    {
        public ValueTask<ToolHookConfig> GetAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    // ---- Post hooks

    [Fact]
    public async Task A_post_hook_may_redact_but_never_lengthen_and_a_deny_withholds_the_result()
    {
        var redact = new FuncPostHook("r", HookTier.Platform, _ => V(HookDecision.Redact("cut", T.Json("\"[x]\""))));
        var longer = new FuncPostHook("l", HookTier.Platform, _ => V(HookDecision.Redact("grow", T.Json("\"a much longer replacement text\""))));
        var deny = new FuncPostHook("d", HookTier.Platform, _ => V(HookDecision.Deny("leak")));
        var ask = new FuncPostHook("k", HookTier.Platform, _ => V(HookDecision.Ask("hmm")));
        var ctx = new HookResultContext(T.Call(), "\"my secret password\"");

        var r = await T.Chain(post: [redact]).EvaluateResultAsync(ctx, CancellationToken.None);
        Assert.False(r.Withheld);
        Assert.Equal("\"[x]\"", r.RedactedResult);
        Assert.True((await T.Chain(post: [longer]).EvaluateResultAsync(ctx, CancellationToken.None)).Withheld);
        Assert.True((await T.Chain(post: [deny]).EvaluateResultAsync(ctx, CancellationToken.None)).Withheld);
        Assert.True((await T.Chain(post: [ask]).EvaluateResultAsync(ctx, CancellationToken.None)).Withheld);
    }

    [Fact]
    public async Task A_faulting_post_hook_withholds_the_result()
    {
        var bad = new FuncPostHook("b", HookTier.Platform, _ => throw new InvalidOperationException());
        var outcome = await T.Chain(post: [bad]).EvaluateResultAsync(new HookResultContext(T.Call(), "{}"), CancellationToken.None);
        Assert.True(outcome.Withheld);
    }

    // ---- Load

    [Fact]
    public async Task Ten_times_the_load_gives_the_same_answers_and_exact_counters()
    {
        const int calls = 20_000;
        var deny = new FuncPreHook("deny-odd", HookTier.Platform, c => ValueTask.FromResult(
            c.Arguments.GetProperty("n").GetInt32() % 2 == 1 ? HookDecision.Deny("odd") : HookDecision.Allowed));
        var yielding = new FuncPreHook("slow", HookTier.Company, async _ => { await Task.Yield(); return HookDecision.Allowed; });
        var chain = T.Chain([deny, yielding], config: T.Cfg(rules: """[{"effect":"ask","tool":"gc.post","args":{"/n":"*0"}}]"""));

        var results = await Task.WhenAll(Enumerable.Range(0, calls).Select(i => Task.Run(async () =>
            await chain.EvaluateCallAsync(T.Call(args: $$"""{"n":{{i}}}"""), CancellationToken.None))));

        Assert.Equal(calls / 2, results.Count(r => r.Verdict == HookVerdict.Deny));
        Assert.Equal(calls / 2, chain.Metrics.Count("deny-odd", HookVerdict.Deny));
        Assert.Equal(calls / 10, results.Count(r => r.Verdict == HookVerdict.Ask));
        Assert.Equal(calls - calls / 2 - calls / 10, results.Count(r => r.Verdict == HookVerdict.Allow));
    }
}
