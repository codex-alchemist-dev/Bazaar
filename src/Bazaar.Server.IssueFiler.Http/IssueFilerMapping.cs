using Bazaar.Contracts.IssueFiler;

namespace Bazaar.Server.IssueFiler.Http;

/// <summary>Maps the module's hold records and decision outcomes to the wire (doc 70 sections 6.3 step 4 and 9.1).</summary>
internal static class IssueFilerMapping
{
    // A hold whose group is unknown still lists; the kind and scope read as unknown rather than being guessed.
    private const string _unknown = "unknown";

    // The labels IssueHoldService puts on the issue it files from a hold; the draft the person approves carries exactly these.
    private static readonly string[] _holdLabels = ["bazaar-auto"];

    internal static IssueHoldDto ToDto(IssueHold hold, IssueGroup? group) => new(
        hold.HoldId,
        hold.RenderedTitle,
        hold.RenderedBody,
        _holdLabels,
        group?.SignalKind ?? _unknown,
        group?.Scope.Kind ?? _unknown,
        group?.Scope.Id ?? _unknown,
        hold.Reason,
        hold.CreatedAt,
        hold.ExpiresAt);

    internal static string OutcomeName(HoldOutcome outcome) => outcome switch
    {
        HoldOutcome.Filed => IssueFilerOutcomes.Filed,
        HoldOutcome.Adopted => IssueFilerOutcomes.Adopted,
        HoldOutcome.Rejected => IssueFilerOutcomes.Rejected,
        HoldOutcome.NotPermitted => IssueFilerOutcomes.Denied,
        HoldOutcome.NotFound => IssueFilerOutcomes.NotFound,
        HoldOutcome.Deferred => IssueFilerOutcomes.Deferred,
        _ => IssueFilerOutcomes.Failed,
    };

    internal static int StatusOf(HoldOutcome outcome) => outcome switch
    {
        HoldOutcome.Filed or HoldOutcome.Adopted or HoldOutcome.Rejected => 200,
        HoldOutcome.NotPermitted => 403,
        HoldOutcome.NotFound => 404,
        HoldOutcome.Deferred => 429,
        _ => 502,
    };
}
