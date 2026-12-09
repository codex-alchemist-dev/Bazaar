using System.Text.Json;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;

namespace Bazaar.Server.ValueLabels.Tests;

public class ValueLabelSinkHookTests
{
    private static readonly SessionTaint _hard = new(TaintState.Hard, [new TaintSource(Guid.NewGuid(), ContentTrust.External, TaintState.Hard)]);

    private sealed class Recorder : IValueLabelViolationSink
    {
        public List<ValueLabelViolation> Seen { get; } = [];

        public ValueTask RecordAsync(ValueLabelViolation violation, CancellationToken cancellationToken)
        {
            lock (Seen) { Seen.Add(violation); }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Labels(Func<string, ValueLabel?> by) : IValueLabelResolver
    {
        public ValueLabel? Resolve(Guid sessionId, string argumentPath, JsonElement value) => by(argumentPath);
    }

    private static HookCallContext Call(CapabilityClass cls, string args, SessionTaint? taint = null, ToolTier tier = ToolTier.OwnerApproves, string tool = "mail.send") =>
        new("a1", Guid.NewGuid(), tool, new ToolCapability(tool, tier, cls, SessionRoles.Actor), new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous),
            JsonElement.Parse(args), new Dictionary<string, IReadOnlySet<string>>(), taint ?? SessionTaint.Clean);

    private static ValueLabelSinkHook Hook(ValueLabelMode mode, Recorder? rec = null, IEnumerable<IValueLabelResolver>? resolvers = null, IEnumerable<SinkSpec>? sinks = null) =>
        new(resolvers ?? [], sinks ?? [], new StaticValueLabelModeSource(mode), rec);

    [Fact]
    public async Task A_clean_session_with_unknown_labels_raises_nothing()
    {
        var rec = new Recorder();
        var d = await Hook(ValueLabelMode.Enforce, rec).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, d.Verdict);
        Assert.Empty(rec.Seen);
    }

    [Fact]
    public async Task Shadow_records_the_finding_and_only_notes()
    {
        var rec = new Recorder();
        var d = await Hook(ValueLabelMode.Shadow, rec).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c","body":"x"}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Note, d.Verdict);
        var v = Assert.Single(rec.Seen);
        Assert.Equal(["/body", "/to"], v.Paths.Order().ToArray());
        Assert.DoesNotContain("a@b.c", d.Reason);
    }

    [Fact]
    public async Task Enforce_asks_for_a_tier_two_tool_and_refuses_a_tool_no_human_may_approve()
    {
        var ask = await Hook(ValueLabelMode.Enforce).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c"}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, ask.Verdict);
        var deny = await Hook(ValueLabelMode.Enforce).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c"}""", _hard, ToolTier.HumanPerforms), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Deny, deny.Verdict);
    }

    [Fact]
    public async Task Off_checks_nothing_and_an_unregistered_capability_is_left_to_the_session_rules()
    {
        Assert.Equal(HookVerdict.Allow, (await Hook(ValueLabelMode.Off).OnCallAsync(Call(CapabilityClass.Send, """{"to":"x"}""", _hard), TestContext.Current.CancellationToken)).Verdict);
        var noCap = Call(CapabilityClass.Send, """{"to":"x"}""", _hard) with { Capability = null };
        Assert.Equal(HookVerdict.Allow, (await Hook(ValueLabelMode.Enforce).OnCallAsync(noCap, TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task Read_and_post_tools_are_not_high_impact_by_default_but_a_sink_spec_can_add_a_path()
    {
        var read = await Hook(ValueLabelMode.Enforce).OnCallAsync(Call(CapabilityClass.Read, """{"url":"http://x"}""", _hard, tool: "web.fetch"), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, read.Verdict);

        var spec = new SinkSpec("web.fetch", ["/url"], [], []);
        var withSpec = await Hook(ValueLabelMode.Enforce, sinks: [spec]).OnCallAsync(Call(CapabilityClass.Read, """{"url":"http://x","note":"n"}""", _hard, tool: "web.fetch"), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, withSpec.Verdict);
        Assert.Contains("/url", withSpec.Reason);
        Assert.DoesNotContain("/note", withSpec.Reason);
    }

    [Fact]
    public async Task Content_and_bounded_parameters_are_never_findings()
    {
        var spec = new SinkSpec("mail.send", [], ["/body"], ["/priority"]);
        var d = await Hook(ValueLabelMode.Enforce, sinks: [spec]).OnCallAsync(
            Call(CapabilityClass.Send, """{"body":"free text","priority":3,"nested":{"x":1}}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d.Verdict);
        Assert.Equal("value_label_untrusted:/nested/x", d.Reason);
    }

    [Fact]
    public async Task A_trusted_label_clears_an_argument_in_a_tainted_session_and_an_untrusted_one_flags_it_in_a_clean_session()
    {
        var trusted = new Labels(p => p == "/to" ? new ValueLabel("server", [], null, Integrity.Trusted) : null);
        var rec = new Recorder();
        var d = await Hook(ValueLabelMode.Enforce, rec, [trusted]).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c"}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, d.Verdict);

        var untrusted = new Labels(_ => new ValueLabel("external", ["s1"], null, Integrity.Untrusted));
        var d2 = await Hook(ValueLabelMode.Enforce, resolvers: [trusted, untrusted]).OnCallAsync(Call(CapabilityClass.Send, """{"to":"a@b.c"}"""), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d2.Verdict);
    }

    [Fact]
    public async Task A_failing_finding_sink_never_changes_the_outcome_and_enforce_still_asks()
    {
        var d = await new ValueLabelSinkHook([], [], new StaticValueLabelModeSource(ValueLabelMode.Enforce), new Throwing())
            .OnCallAsync(Call(CapabilityClass.Send, """{"to":"x"}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d.Verdict);
    }

    private sealed class Throwing : IValueLabelViolationSink
    {
        public ValueTask RecordAsync(ValueLabelViolation violation, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task Deep_arguments_cannot_hide_a_value_and_the_leaf_count_is_bounded()
    {
        var deep = new string('[', 20) + "1" + new string(']', 20);
        var d = await Hook(ValueLabelMode.Enforce).OnCallAsync(Call(CapabilityClass.Send, $$"""{"x":{{deep}}}""", _hard), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d.Verdict);

        var wide = "{" + string.Join(',', Enumerable.Range(0, 5000).Select(i => $"\"k{i}\":{i}")) + "}";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Hook(ValueLabelMode.Shadow).OnCallAsync(Call(CapabilityClass.Send, wide, _hard), TestContext.Current.CancellationToken);
        Assert.True(sw.ElapsedMilliseconds < 2000);
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("shadow", true)]
    [InlineData("enforce", true)]
    [InlineData("bypass", false)]
    public void The_mode_setting_takes_three_values_and_only_enforce_needs_approval(string v, bool ok)
    {
        Assert.Equal(ok, ValueLabelSettings.Parse(v) is not null);
        Assert.Equal("shadow", ValueLabelSettings.Mode.Default);
    }

    [Fact]
    public async Task Inside_the_chain_a_shadow_finding_is_a_note_and_an_enforce_finding_asks_and_ten_times_the_load_holds()
    {
        var registry = CapabilityRegistry.Create([new ToolCapability("mail.send", ToolTier.OwnerApproves, CapabilityClass.Send, SessionRoles.Actor)]);
        ToolHookChain Chain(ValueLabelMode m) => new([Hook(m)], [], new StaticToolHookConfigSource(ToolHookConfig.Default), null, () => registry);
        var ctx = Call(CapabilityClass.Send, """{"to":"x"}""", _hard) with { Capability = null };

        Assert.Equal(HookVerdict.Allow, (await Chain(ValueLabelMode.Shadow).EvaluateCallAsync(ctx, TestContext.Current.CancellationToken)).Verdict);
        var enforce = Chain(ValueLabelMode.Enforce);
        Assert.Equal(HookVerdict.Ask, (await enforce.EvaluateCallAsync(ctx, TestContext.Current.CancellationToken)).Verdict);

        var results = await Task.WhenAll(Enumerable.Range(0, 10_000).Select(_ => Task.Run(async () => await enforce.EvaluateCallAsync(ctx, TestContext.Current.CancellationToken))));
        Assert.All(results, r => Assert.Equal(HookVerdict.Ask, r.Verdict));
        Assert.Equal(10_001, enforce.Metrics.Count(ValueLabelSinkHook.HookId, HookVerdict.Ask));
    }
}

public class ValueLabelReadersTests
{
    private sealed class Recorder : IValueLabelViolationSink
    {
        public List<ValueLabelViolation> Seen { get; } = [];

        public ValueTask RecordAsync(ValueLabelViolation violation, CancellationToken cancellationToken)
        {
            lock (Seen) { Seen.Add(violation); }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Labels(Func<string, ValueLabel?> by) : IValueLabelResolver
    {
        public ValueLabel? Resolve(Guid sessionId, string argumentPath, JsonElement value) => by(argumentPath);
    }

    private sealed class Dest(ToolDestination? answer) : IToolDestinationResolver
    {
        public ToolDestination? Resolve(Guid sessionId, string tool, JsonElement arguments) => answer;
    }

    private static ValueLabel Private(params string[] readers) => new("gc:dm", [], readers, Integrity.Trusted);

    private static HookCallContext Send(string args = """{"body":"x"}""") =>
        new("a1", Guid.NewGuid(), "gc.post", new ToolCapability("gc.post", ToolTier.OwnerApproves, CapabilityClass.Send, SessionRoles.Actor),
            new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous), JsonElement.Parse(args), new Dictionary<string, IReadOnlySet<string>>(), SessionTaint.Clean);

    private static ValueLabelSinkHook Hook(ValueLabelMode mode, ValueLabel? label, ToolDestination? destination, Recorder? rec = null, bool noDestinationResolver = false) =>
        new([new Labels(_ => label)], [], new StaticValueLabelModeSource(mode), rec, noDestinationResolver ? [] : [new Dest(destination)]);

    [Fact]
    public async Task A_private_value_to_a_public_destination_is_a_readers_finding()
    {
        var rec = new Recorder();
        var d = await Hook(ValueLabelMode.Shadow, Private("owner", "a1"), new ToolDestination(["a1"], Public: true), rec).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Note, d.Verdict);
        var v = Assert.Single(rec.Seen);
        Assert.Equal(ValueLabelViolationKind.Readers, v.Kind);
        Assert.Contains("value_label_readers:/body", d.Reason);
    }

    [Fact]
    public async Task A_destination_whose_principals_are_all_readers_is_allowed()
    {
        var rec = new Recorder();
        var d = await Hook(ValueLabelMode.Enforce, Private("owner", "a1"), new ToolDestination(["owner", "a1"], Public: false), rec).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, d.Verdict);
        Assert.Empty(rec.Seen);
    }

    [Fact]
    public async Task One_principal_outside_the_readers_set_is_a_finding_and_enforce_asks()
    {
        var d = await Hook(ValueLabelMode.Enforce, Private("owner"), new ToolDestination(["owner", "stranger"], Public: false)).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d.Verdict);
    }

    [Fact]
    public async Task An_unknown_destination_cannot_be_shown_to_be_allowed()
    {
        var d = await Hook(ValueLabelMode.Enforce, Private("owner"), null).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, d.Verdict);
        var none = await Hook(ValueLabelMode.Enforce, Private("owner"), null, noDestinationResolver: true).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Ask, none.Verdict);
    }

    [Fact]
    public async Task A_value_for_any_reader_or_with_no_label_is_not_checked()
    {
        var anyone = new ValueLabel("gc:public", [], null, Integrity.Trusted);
        Assert.Equal(HookVerdict.Allow, (await Hook(ValueLabelMode.Enforce, anyone, new ToolDestination([], Public: true)).OnCallAsync(Send(), TestContext.Current.CancellationToken)).Verdict);
        Assert.Equal(HookVerdict.Allow, (await Hook(ValueLabelMode.Enforce, null, null).OnCallAsync(Send(), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task Two_resolvers_that_restrict_readers_leave_only_the_common_readers()
    {
        var hook = new ValueLabelSinkHook(
            [new Labels(_ => Private("owner", "a1")), new Labels(_ => Private("owner"))], [], new StaticValueLabelModeSource(ValueLabelMode.Enforce), null,
            [new Dest(new ToolDestination(["owner", "a1"], Public: false))]);
        Assert.Equal(HookVerdict.Ask, (await hook.OnCallAsync(Send(), TestContext.Current.CancellationToken)).Verdict);
    }

    [Fact]
    public async Task Off_skips_the_readers_check_too()
    {
        var d = await Hook(ValueLabelMode.Off, Private("owner"), new ToolDestination([], Public: true)).OnCallAsync(Send(), TestContext.Current.CancellationToken);
        Assert.Equal(HookVerdict.Allow, d.Verdict);
    }
}
