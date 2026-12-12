using System.Text;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;

namespace Bazaar.Server.GcPing;

/// <summary>
/// The production <see cref="IAgentPinger"/>: the logic the team chat tools used to carry themselves (doc 93 section 10), moved here so the
/// two kinds of visible ping share one module. Every collaborator is optional; without them the answer is <see cref="AgentPingStatus.Unavailable"/>.
/// </summary>
public sealed class AgentPinger(IAgentRefPostSink? sink, IGcMentionDirectory? directory) : IAgentPinger
{
    /// <inheritdoc />
    public async Task<AgentPingOutcome> CheckAsync(Guid agentId, Guid gcId, IReadOnlyList<Guid> toAgentIds, CancellationToken ct)
    {
        if (directory is null || sink is null)
        {
            return new AgentPingOutcome(AgentPingStatus.Unavailable);
        }

        var roster = await directory.LoadAsync(gcId, ct).ConfigureAwait(false);
        if (roster.ActiveMembers.All(m => m.PrincipalId != agentId))
        {
            return new AgentPingOutcome(AgentPingStatus.NotAMember);
        }

        var handles = new List<string>();
        foreach (var target in toAgentIds.Distinct().Where(t => t != agentId))
        {
            var member = roster.ActiveMembers.FirstOrDefault(m => m.PrincipalId == target);
            if (member is null)
            {
                return new AgentPingOutcome(AgentPingStatus.TargetNotAMember);
            }

            if (string.IsNullOrWhiteSpace(member.Handle))
            {
                return new AgentPingOutcome(AgentPingStatus.NoHandle);
            }

            handles.Add(member.Handle);
        }

        return new AgentPingOutcome(AgentPingStatus.Posted, 0, handles);
    }

    /// <inheritdoc />
    public async Task<AgentPingOutcome> PostAsync(
        Guid agentId, Guid turnId, Guid gcId, IReadOnlyList<Guid> toAgentIds, string text, IReadOnlyList<AgentPostRef> refs,
        AgentPostOrigin origin, int maxMessageBytes, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0', StringComparison.Ordinal))
        {
            return new AgentPingOutcome(AgentPingStatus.InvalidMessage);
        }

        var check = await CheckAsync(agentId, gcId, toAgentIds, ct).ConfigureAwait(false);
        if (check.Status != AgentPingStatus.Posted)
        {
            return check;
        }

        var handles = check.Handles ?? [];
        var line = new StringBuilder();
        foreach (var handle in handles)
        {
            line.Append('@').Append(handle).Append(' ');
        }

        line.Append(text.Trim());
        var body = line.ToString();
        if (Encoding.UTF8.GetByteCount(body) > maxMessageBytes)
        {
            return new AgentPingOutcome(AgentPingStatus.InvalidMessage);
        }

        try
        {
            var result = await sink!.PostWithRefsAsync(agentId, turnId, gcId.ToString("D"), body, origin, refs, ct).ConfigureAwait(false);
            return new AgentPingOutcome(AgentPingStatus.Posted, result.Seq, handles);
        }
        catch (AgentPostRefusedException)
        {
            return new AgentPingOutcome(AgentPingStatus.Refused);
        }
    }
}
