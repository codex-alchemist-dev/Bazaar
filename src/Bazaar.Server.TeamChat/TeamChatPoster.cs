using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.TeamChat;

/// <summary>
/// The three chat tools' only way to write (docs/design/93, section 10 [PROPOSED]): a hand-off, a review request and an opening line are
/// all a message in a GC that a person can read, never a hidden queue. It adds the size limit of <see cref="TeamChatOptions"/> and hands the
/// rest to <see cref="IAgentPinger"/>, the one agent-authored mention poster in <c>Bazaar.Server.GcPing</c> (doc 06, "Visible pings").
/// </summary>
public sealed class TeamChatPoster(IAgentPinger? pinger, TeamChatOptions options)
{
    /// <summary>Checks that <paramref name="agentId"/> and every named agent are members of the GC and the named ones have handles; posts nothing.</summary>
    public Task<AgentPingOutcome> CheckAsync(Guid agentId, Guid gcId, IReadOnlyList<Guid> toAgentIds, CancellationToken ct) =>
        pinger is null ? Task.FromResult(new AgentPingOutcome(AgentPingStatus.Unavailable)) : pinger.CheckAsync(agentId, gcId, toAgentIds, ct);

    /// <summary>Posts <paramref name="text"/> in <paramref name="gcId"/>, pinging <paramref name="toAgentIds"/>.</summary>
    public Task<AgentPingOutcome> PostAsync(
        Guid agentId, Guid turnId, Guid gcId, IReadOnlyList<Guid> toAgentIds, string text, IReadOnlyList<AgentPostRef> refs,
        AgentPostOrigin origin, CancellationToken ct) =>
        pinger is null
            ? Task.FromResult(new AgentPingOutcome(AgentPingStatus.Unavailable))
            : pinger.PostAsync(agentId, turnId, gcId, toAgentIds, text, refs, origin, options.MaxMessageBytes, ct);
}
