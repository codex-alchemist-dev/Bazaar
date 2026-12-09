using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Security.Policy;

/// <summary>
/// The pure decision table for tool calls. The only side effect is counting an allowed call against its quota.
/// Fails closed: an unknown tool, an unknown role or a malformed context is denied.
/// </summary>
public sealed class ToolPolicyEngine(CapabilityRegistry registry, IRateBucketStore rateBuckets, PolicyOptions options) : IToolPolicyEngine
{
    private readonly CapabilityRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    private readonly IRateBucketStore _rateBuckets = rateBuckets ?? throw new ArgumentNullException(nameof(rateBuckets));
    private readonly PolicyOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public PolicyDecision Evaluate(DispatchContext context)
    {
        var decision = Decide(context);

        if (decision.Outcome != PolicyOutcome.Allow || !_registry.TryGet(context.Tool, out var tool) || tool.Rate is null)
        {
            return decision;
        }

        var check = _rateBuckets.TryConsume(BucketKey(context), tool.Rate, context.Now);
        return check.Allowed ? decision : new PolicyDecision(PolicyOutcome.Deny, PolicyReason.RateLimited);
    }

    /// <inheritdoc />
    /// <remarks>Runs the same decision table as <see cref="Evaluate"/> and stops before the quota, so it counts nothing.</remarks>
    public PolicyDecision Probe(DispatchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Decide(context);
    }

    private PolicyDecision Decide(DispatchContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.AgentId) || string.IsNullOrWhiteSpace(context.Tool))
        {
            return new PolicyDecision(PolicyOutcome.Deny, PolicyReason.UnknownTool);
        }

        if (!_registry.TryGet(context.Tool, out var tool))
        {
            return new PolicyDecision(PolicyOutcome.Deny, PolicyReason.UnknownTool);
        }

        byte[] dispatchHash;
        try
        {
            dispatchHash = DispatchHash.Compute(context);
        }
        catch (ArgumentException)
        {
            return new PolicyDecision(PolicyOutcome.Deny, PolicyReason.MalformedArguments);
        }

        if (!IsSingleRole(context.Role) || (tool.Roles & context.Role) == 0)
        {
            return new PolicyDecision(PolicyOutcome.Deny, PolicyReason.RoleNotPermitted);
        }

        // Hard taint is a fixed gate (doc 15): it escalates Tier 1 to Tier 2 and blocks Tier 2 without a per-action approval.
        var hard = context.Taint.State == TaintState.Hard;
        var effective = tool.Tier == ToolTier.AutonomousWithNotice && hard ? ToolTier.OwnerApproves : tool.Tier;

        var decision = effective switch
        {
            ToolTier.Denied => new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied),
            ToolTier.HumanPerforms => new PolicyDecision(PolicyOutcome.Deny, PolicyReason.HumanPerformsAction),
            ToolTier.Autonomous => new PolicyDecision(PolicyOutcome.Allow, PolicyReason.Autonomous),
            ToolTier.AutonomousWithNotice => new PolicyDecision(PolicyOutcome.Allow, PolicyReason.NoticeRequired),
            ToolTier.OwnerApproves => DecideTier2(context, dispatchHash, hard),
            _ => new PolicyDecision(PolicyOutcome.Deny, PolicyReason.TierDenied),
        };

        return decision;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Uses the tool's <see cref="ToolCapability.ResultTaint"/>. A tool the registry does not know, or a blank tool name,
    /// counts as <see cref="ToolResultTaint.Hard"/> (fail closed). The engine only computes the value; the caller stores it.
    /// </remarks>
    public SessionTaint TaintAfterResult(DispatchContext context, Guid resultId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(context.Taint);

        var declared = !string.IsNullOrWhiteSpace(context.Tool) && _registry.TryGet(context.Tool, out var tool)
            ? tool.ResultTaint
            : ToolResultTaint.Hard;

        return declared == ToolResultTaint.None
            ? context.Taint
            : TaintRules.Apply(context.Taint, new TaintInput(resultId, ContentTrust.External), TaintPolicy.Default);
    }

    private PolicyDecision DecideTier2(DispatchContext context, byte[] dispatchHash, bool hard)
    {
        if (context.Grant is { } grant && GrantCovers(grant, context, dispatchHash))
        {
            return new PolicyDecision(PolicyOutcome.Allow, PolicyReason.ApprovedByGrant);
        }

        if (hard)
        {
            return new PolicyDecision(PolicyOutcome.RequireApproval, PolicyReason.HardTaintTier2);
        }

        return _options.Tier2WhenUntainted == Tier2WhenUntainted.Always
            ? new PolicyDecision(PolicyOutcome.RequireApproval, PolicyReason.OwnerApprovalRequired)
            : new PolicyDecision(PolicyOutcome.Allow, PolicyReason.UntaintedTier2Allowed);
    }

    /// <summary>
    /// A grant covers one call only: same agent, same tool, same dispatch hash (so the same args, target and taint), and not expired.
    /// The approval service checks these too; the engine repeats them so a bad grant cannot pass by a caller's mistake.
    /// </summary>
    private static bool GrantCovers(VerifiedApproval grant, DispatchContext context, byte[] dispatchHash) =>
        grant.AgentId == context.AgentId
        && grant.Tool == context.Tool
        && grant.ExpiresAt > context.Now
        && grant.ArgsHash.AsSpan().SequenceEqual(dispatchHash);

    private static bool IsSingleRole(SessionRoles role) => role is SessionRoles.Reader or SessionRoles.Actor;

    private static string BucketKey(DispatchContext context) =>
        $"tool|{context.AgentId}|{context.Platform ?? "-"}|{context.Tool}";
}
