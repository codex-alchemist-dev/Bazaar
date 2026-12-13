using System.Text.Json.Nodes;
using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.RyuseiFuda.Intake.Tests;

/// <summary>What <c>kanban.transition</c> tells a model after a refusal or a conflict (docs/design/12, "What the assignment wake shows"): a next step in fixed text.</summary>
public sealed class TransitionHintTests
{
    [Fact]
    public void A_conflict_names_the_version_to_retry_with()
    {
        var node = KanbanTransitionTool.Shape(TransitionResult.Conflict(7));
        Assert.Equal("conflict", node["status"]!.GetValue<string>());
        Assert.Contains("expectedVersion 7", node["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TransitionOutcome.NeedsLinks, "git_commit")]
    [InlineData(TransitionOutcome.NotATransition, "in_progress")]
    [InlineData(TransitionOutcome.MissingReason, "reason")]
    public void A_refusal_that_a_model_can_fix_carries_a_next_step(TransitionOutcome outcome, string mentions)
    {
        var node = KanbanTransitionTool.Shape(TransitionResult.Refused(outcome, []));
        Assert.Contains(mentions, ((JsonObject)node)["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_with_no_hint_adds_no_message()
    {
        var node = KanbanTransitionTool.Shape(TransitionResult.Refused(TransitionOutcome.NotAuthorised, []));
        Assert.False(node.ContainsKey("message"));
    }
}
