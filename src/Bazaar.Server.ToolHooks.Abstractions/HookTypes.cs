using System.Text.Json;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.ToolHooks;

/// <summary>Who owns a hook (doc 80 section 6.4a). Lower numbers run first and can never be overridden by a higher number.</summary>
public enum HookTier
{
    /// <summary>Shipped by modules and the install.</summary>
    Platform = 0,

    /// <summary>Set by the operator.</summary>
    Company = 1,

    /// <summary>One agent's own configuration, set by the operator or owner, never by agent text.</summary>
    Agent = 2,
}

/// <summary>What one hook says about one call.</summary>
public enum HookVerdict
{
    /// <summary>No objection. It never grants anything the policy engine refused.</summary>
    Allow,

    /// <summary>Hold the call for owner approval, with the hook's reason on the card.</summary>
    Ask,

    /// <summary>Refuse the call.</summary>
    Deny,

    /// <summary>Run the call with narrowed arguments (before) or a redacted result (after).</summary>
    Modify,

    /// <summary>Advisory only (the action critic, doc 15). Recorded and shown; changes nothing.</summary>
    Note,
}

/// <summary>One hook's answer. A null answer, a throw and a timeout all count as <see cref="HookVerdict.Deny"/>.</summary>
/// <param name="Verdict">The verdict.</param>
/// <param name="Reason">Short reason for the audit record and the approval card. Never put secrets in it.</param>
/// <param name="ModifiedArguments">For a before-hook Modify: the narrowed arguments.</param>
/// <param name="RedactedResult">For an after-hook Modify: the redacted or truncated result.</param>
public sealed record HookDecision(HookVerdict Verdict, string Reason, JsonElement? ModifiedArguments = null, JsonElement? RedactedResult = null)
{
    /// <summary>No objection.</summary>
    public static HookDecision Allowed { get; } = new(HookVerdict.Allow, "allow");

    /// <summary>Refuses the call.</summary>
    public static HookDecision Deny(string reason) => new(HookVerdict.Deny, reason);

    /// <summary>Holds the call for approval.</summary>
    public static HookDecision Ask(string reason) => new(HookVerdict.Ask, reason);

    /// <summary>An advisory note.</summary>
    public static HookDecision Note(string reason) => new(HookVerdict.Note, reason);

    /// <summary>Narrows the arguments.</summary>
    public static HookDecision Narrow(string reason, JsonElement arguments) => new(HookVerdict.Modify, reason, ModifiedArguments: arguments);

    /// <summary>Redacts or truncates the result.</summary>
    public static HookDecision Redact(string reason, JsonElement result) => new(HookVerdict.Modify, reason, RedactedResult: result);
}

/// <summary>
/// What a before-hook may see. No secrets and no way to call a tool.
/// </summary>
/// <param name="AgentId">Calling agent.</param>
/// <param name="SessionId">Session the call runs in.</param>
/// <param name="Tool">Tool name.</param>
/// <param name="Capability">The tool's registered capability, or null when the registry does not know it.</param>
/// <param name="PolicyDecision">The policy engine's decision so far.</param>
/// <param name="Arguments">The call's arguments.</param>
/// <param name="ArgLabels">Value labels per argument JSON pointer (doc 15 "Value labels"). Empty until a labeller is registered.</param>
/// <param name="Taint">The session's taint now.</param>
public sealed record HookCallContext(
    string AgentId,
    Guid SessionId,
    string Tool,
    ToolCapability? Capability,
    PolicyDecision PolicyDecision,
    JsonElement Arguments,
    IReadOnlyDictionary<string, IReadOnlySet<string>> ArgLabels,
    SessionTaint Taint);

/// <summary>What an after-hook may see: the call and the result text.</summary>
/// <param name="Call">The call, with the arguments that actually ran.</param>
/// <param name="ResultJson">The tool's result.</param>
public sealed record HookResultContext(HookCallContext Call, string ResultJson);

/// <summary>A check that runs after the policy engine and before the tool (doc 80 section 6.4a).</summary>
public interface IPreToolHook
{
    /// <summary>Stable id for the audit record and the health counters.</summary>
    string Id { get; }

    /// <summary>The tier the hook belongs to.</summary>
    HookTier Tier { get; }

    /// <summary>Judges one call.</summary>
    ValueTask<HookDecision> OnCallAsync(HookCallContext context, CancellationToken cancellationToken);
}

/// <summary>A check that runs after the tool returned.</summary>
public interface IPostToolHook
{
    /// <summary>Stable id for the audit record and the health counters.</summary>
    string Id { get; }

    /// <summary>The tier the hook belongs to.</summary>
    HookTier Tier { get; }

    /// <summary>Judges one result. <see cref="HookVerdict.Modify"/> may only redact or truncate it.</summary>
    ValueTask<HookDecision> OnResultAsync(HookResultContext context, CancellationToken cancellationToken);
}

/// <summary>The install-wide mode (<c>toolhooks.mode</c>). There is deliberately no mode that skips approval.</summary>
public enum ToolHookMode
{
    /// <summary>Rules apply on top of the section 6.4 checks.</summary>
    Normal = 0,

    /// <summary>Only read-class tools run; everything else is denied. The wire name is <c>plan</c>.</summary>
    Plan = 1,

    /// <summary>Every call that is not a read-class call asks, unless an allow rule lists it. The wire name is <c>ask-all</c>.</summary>
    AskAll = 2,
}
