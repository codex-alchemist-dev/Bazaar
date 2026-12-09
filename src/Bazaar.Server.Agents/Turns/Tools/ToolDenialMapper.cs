using Bazaar.Server.Security.Policy;

namespace Bazaar.Server.Agents.Turns.Tools;

/// <summary>
/// Turns a policy decision into the typed denial the model reads (doc 17, "Typed denial"). Pure, so the mapping is testable
/// without a dispatcher. The reason is the PolicyReason name, so it matches the audit record.
/// </summary>
public static class ToolDenialMapper
{
    /// <summary>The denial for a call the policy refused or held for approval.</summary>
    public static ToolDenial ForPolicy(PolicyOutcome outcome, PolicyReason reason) => new(
        reason.ToString(),
        NeededTierFor(reason),
        outcome == PolicyOutcome.RequireApproval && reason is PolicyReason.HardTaintTier2 or PolicyReason.OwnerApprovalRequired);

    /// <summary>The denial for a call the dispatcher refused before the policy ran. No tier unlocks these, and none can be requested.</summary>
    public static ToolDenial ForDispatcher(string code) => new(code, null, false);

    private static string? NeededTierFor(PolicyReason reason) => reason switch
    {
        PolicyReason.HumanPerformsAction => "human",
        PolicyReason.HardTaintTier2 or PolicyReason.OwnerApprovalRequired => "owner_approval",
        _ => null,
    };
}
