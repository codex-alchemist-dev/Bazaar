using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;

namespace Bazaar.Server.GcPing;

/// <summary>Why an agent-authored ping did not happen.</summary>
public enum AgentPingStatus
{
    /// <summary>The message is in the GC.</summary>
    Posted,

    /// <summary>The caller is not a current member of the GC.</summary>
    NotAMember,

    /// <summary>A named agent is not a current member of the GC.</summary>
    TargetNotAMember,

    /// <summary>A named agent has no mention handle, so no visible ping can be written.</summary>
    NoHandle,

    /// <summary>The message is empty or too long.</summary>
    InvalidMessage,

    /// <summary>The post path refused it (loop guard).</summary>
    Refused,

    /// <summary>The host has no agent post sink or mention directory, so nothing can be posted.</summary>
    Unavailable,
}

/// <summary>What <see cref="IAgentPinger"/> did.</summary>
/// <param name="Status">The result.</param>
/// <param name="Seq">The message's sequence when posted.</param>
/// <param name="Handles">The handles pinged, in order.</param>
public sealed record AgentPingOutcome(AgentPingStatus Status, long Seq = 0, IReadOnlyList<string>? Handles = null);

/// <summary>
/// The agent-authored half of the one visible-mention poster (docs/design/06, "Visible pings" [PROPOSED]). <see cref="IGcPinger"/> posts as the
/// system principal; this port posts as an agent, with one <c>@handle</c> for each named teammate in front of the text and references attached,
/// through the ordinary agent post path (loop guard, mention parsing, inbox rows). Both halves live in <c>Bazaar.Server.GcPing</c>, so there is
/// one place that turns a name into a visible mention.
/// </summary>
public interface IAgentPinger
{
    /// <summary>Checks that the caller and every named agent are members of the GC and the named ones have handles; posts nothing.</summary>
    Task<AgentPingOutcome> CheckAsync(Guid agentId, Guid gcId, IReadOnlyList<Guid> toAgentIds, CancellationToken ct);

    /// <summary>Posts <paramref name="text"/> in <paramref name="gcId"/> as the agent, pinging <paramref name="toAgentIds"/>; the body may not exceed <paramref name="maxMessageBytes"/> UTF-8 bytes.</summary>
    Task<AgentPingOutcome> PostAsync(
        Guid agentId, Guid turnId, Guid gcId, IReadOnlyList<Guid> toAgentIds, string text, IReadOnlyList<AgentPostRef> refs,
        AgentPostOrigin origin, int maxMessageBytes, CancellationToken ct);
}
