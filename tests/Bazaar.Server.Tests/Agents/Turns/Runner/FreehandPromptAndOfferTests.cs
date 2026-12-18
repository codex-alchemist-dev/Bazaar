using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Freehand;
using Bazaar.Server.Gateway.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Agents.Turns.Runner;

/// <summary>The short prompt and the shell-first tool offer of the freehand profile (doc 06 "Harness profiles" item 3, doc 17 "Freehand profile" item 2).</summary>
public sealed class FreehandPromptAndOfferTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] _names = ["shell", "read", "edit", "search", "git_diff", "git_commit", "run_checks", "git_push_draft_pr", "context.read", "context.replace"];

    private static readonly ModelToolDefinition[] _catalogue = [.. _names.Select(n => new ModelToolDefinition(n, "Tool.", """{"type":"object"}"""))];

    private static ScriptStep.Emit Finish(StopReason reason) => new(new ModelEvent.Done(reason, "test-model"));

    private static ScriptStep[] Call(string id) =>
    [
        new ScriptStep.Emit(new ModelEvent.ToolCallStart(id, "shell")),
        new ScriptStep.Emit(new ModelEvent.ToolCallArgsDelta(id, "{}")),
        new ScriptStep.Emit(new ModelEvent.ToolCallEnd(id)),
        Finish(StopReason.ToolUse),
    ];

    private static ScriptStep[] Text(string text) => [new ScriptStep.Emit(new ModelEvent.TextDelta(text)), Finish(StopReason.EndTurn)];

    private static FakeContextAssembler? _lastAssembler;

    private static async Task<FakeProvider> RunAsync(HarnessProfile profile, string[] allowlist, int repeats = 0)
    {
        var provider = new FakeProvider();
        var assembler = _lastAssembler = new FakeContextAssembler();
        for (var i = 0; i < repeats; i++)
            provider.EnqueueCall(Call("c" + i));
        provider.EnqueueCall(Text("Done."));
        var runner = new TurnRunner(
            new ToolResultPipelineTests.MemLeases(), new ToolResultPipelineTests.MemInbox(), new ToolResultPipelineTests.MemTurns(), new ToolResultPipelineTests.MemSteps(),
            new RunnerGateway(provider), assembler, new FakeToolDispatcher(), new FakePostSink(), new FakeTimeProvider(DateTimeOffset.Parse("2026-12-18T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture)),
            new TurnRunnerOptions { ToolCatalogue = _catalogue, Meter = false });
        var request = new TurnRunRequest(Guid.CreateVersion7(), Guid.CreateVersion7(), TurnRole.Actor, "mention", [], "turn-a", "route", allowlist, TriggerGcId: "gc-1") { Profile = profile };
        await runner.RunAsync(request, Ct);
        return provider;
    }

    [Fact]
    public async Task Freehand_offers_the_shell_and_boundary_tools_but_not_the_file_tools()
    {
        var provider = await RunAsync(HarnessProfile.Freehand, _names);

        var offered = provider.Calls[0].Tools.Select(t => t.Name).ToArray();
        Assert.Equal(["context.read", "context.replace", "git_push_draft_pr", "run_checks", "shell"], offered.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_context_request_carries_the_profile_so_sources_can_leave_advice_out()
    {
        await RunAsync(HarnessProfile.Freehand, ["shell"]);

        Assert.Equal(HarnessProfile.Freehand, Assert.Single(_lastAssembler!.Requests).Profile);
    }

    [Fact]
    public async Task Guided_offers_everything_the_allowlist_names_and_adds_no_prompt()
    {
        var provider = await RunAsync(HarnessProfile.Guided, _names);

        Assert.Equal(_names.Length, provider.Calls[0].Tools.Count);
        Assert.DoesNotContain(provider.Calls[0].Messages, m => m.Text.Contains("You work in a loop", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Freehand_appends_one_short_runtime_text_to_the_system_message()
    {
        var provider = await RunAsync(HarnessProfile.Freehand, _names);

        var messages = provider.Calls[0].Messages;
        Assert.Equal(2, messages.Count);
        Assert.Equal(ModelRole.System, messages[0].Role);
        Assert.StartsWith("system\n\nYou work in a loop", messages[0].Text, StringComparison.Ordinal);
        var words = messages[0].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.InRange(words, 120, 220);
        Assert.Contains("context.replace", messages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_freehand_allowlist_gains_the_context_tools_once()
    {
        var list = FreehandToolOffer.WithContextTools(["shell", "context.read"]);

        Assert.Equal(["shell", "context.read", "context.replace"], list);
    }

    [Fact]
    public async Task The_context_sentence_is_left_out_while_the_context_tools_are_not_offered()
    {
        var provider = await RunAsync(HarnessProfile.Freehand, ["shell", "run_checks"]);

        Assert.DoesNotContain(provider.Calls[0].Messages, m => m.Text.Contains("context.read", StringComparison.Ordinal));
        Assert.Contains(provider.Calls[0].Messages, m => m.Text.Contains("You work in a loop", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HarnessProfile.Guided, true)]
    [InlineData(HarnessProfile.Freehand, false)]
    public async Task The_advisory_repeat_nudge_is_on_for_guided_and_off_for_freehand(HarnessProfile profile, bool nudged)
    {
        var provider = await RunAsync(profile, ["shell"], repeats: 3);

        var results = provider.Calls[^1].Messages.Where(m => m.Role == ModelRole.Tool).Select(m => m.Text);
        Assert.Equal(nudged, results.Any(t => t.Contains(Bazaar.Server.Agents.Turns.ToolResults.RepeatNudge.Reminder, StringComparison.Ordinal)));
    }
}
