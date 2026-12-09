namespace Bazaar.Server.VmEgress;

/// <summary>What the decider says about one request that already passed the static allowlist (doc 16 WP9, egress decider).</summary>
public enum EgressDecision
{
    /// <summary>Let the request through. The only answer that is not a refusal.</summary>
    Allow = 1,

    /// <summary>Refuse the request.</summary>
    Deny = 2,

    /// <summary>
    /// Park the connection and file an approval for exactly this request. Under hard taint a hold is an immediate deny.
    /// </summary>
    Hold = 3,
}

/// <summary>The reason codes written to the audit row of every decider decision (doc 16 WP9).</summary>
public static class EgressDecisionReasons
{
    /// <summary>The decider (or an approved hold) allowed the request.</summary>
    public const string Allowed = "allowed";

    /// <summary>The decider refused, or asked for a hold under hard taint.</summary>
    public const string DeniedByDecider = "denied_by_decider";

    /// <summary>A hold was filed and no approval arrived before the hold timer ran out.</summary>
    public const string HoldExpired = "hold_expired";

    /// <summary>The decider did not answer before <c>vm.egress.decider_timeout</c>.</summary>
    public const string DeciderTimeout = "decider_timeout";

    /// <summary>The decider or the taint reader threw, returned an unknown answer, or the approval gate failed.</summary>
    public const string DeciderFault = "decider_fault";

    /// <summary>No decider is registered.</summary>
    public const string NoDecider = "no_decider";
}

/// <summary>
/// One request as the decider sees it. It carries no secret value and no body. The path can hold secrets, so it is never audited;
/// the audit row carries a digest instead.
/// </summary>
/// <param name="AgentId">Agent whose proxy carries the request.</param>
/// <param name="Host">Normalised target host.</param>
/// <param name="Port">Target port.</param>
/// <param name="SniOrHost">The SNI the tunnel is pinned to (CONNECT) or the Host value (plain HTTP). Always equal to <paramref name="Host"/> today.</param>
/// <param name="Method">HTTP method for plain HTTP, or null for a CONNECT tunnel.</param>
/// <param name="PathAndQuery">Request target in origin form for plain HTTP, or null for a CONNECT tunnel.</param>
/// <param name="HardTainted">True when the agent's session has seen external content (doc 15 hard taint).</param>
/// <param name="LeaseId">The credential lease in use, if any. Never a secret.</param>
public sealed record EgressDecisionRequest(
    string AgentId,
    string Host,
    int Port,
    string SniOrHost,
    string? Method,
    string? PathAndQuery,
    bool HardTainted,
    string? LeaseId);

/// <summary>
/// Per-request decision after the static allowlist (doc 16 WP9). Tighten-only: it can refuse or hold a destination the allowlist
/// allows, and it can never allow one the allowlist refuses (the proxy does not call it for those). Anything but an explicit
/// <see cref="EgressDecision.Allow"/> is a refusal, including an exception and running out of time.
/// </summary>
public interface IEgressDecider
{
    /// <summary>Decides one request. Honour <paramref name="ct"/>; the proxy also stops waiting at the timer.</summary>
    ValueTask<EgressDecision> DecideAsync(EgressDecisionRequest request, CancellationToken ct);
}

/// <summary>
/// Reads whether an agent's session is hard-tainted (doc 15). It throws when it cannot know; the proxy then refuses
/// (<see cref="EgressDecisionReasons.DeciderFault"/>).
/// </summary>
public interface IEgressRequestTaintSource
{
    /// <summary>True when the agent's session has seen external content.</summary>
    ValueTask<bool> IsHardTaintedAsync(string agentId, CancellationToken ct);
}
