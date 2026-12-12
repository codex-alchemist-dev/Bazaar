using System.Text;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;

namespace Bazaar.Server.TeamChat;

/// <summary>Why a team chat post did not happen.</summary>
public enum PostStatus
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

/// <summary>What <see cref="TeamChatPoster"/> did.</summary>
/// <param name="Status">The result.</param>
/// <param name="Seq">The message's sequence when posted.</param>
/// <param name="Handles">The handles pinged, in order.</param>
public sealed record PostOutcome(PostStatus Status, long Seq = 0, IReadOnlyList<string>? Handles = null);

/// <summary>
/// Posts a visible message with one <c>@handle</c> for each person it pings, in front of the caller's text, and attaches references to it
/// (docs/design/93, section 10 [PROPOSED]). It is the only way the three tools write: a hand-off, a review request and an opening line are
/// all a message in a GC that a person can read, never a hidden queue.
/// </summary>
public sealed class TeamChatPoster(IAgentRefPostSink? sink, IGcMentionDirectory? directory, TeamChatOptions options)
{
    /// <summary>Checks that <paramref name="agentId"/> and every named agent are members of the GC and the named ones have handles; posts nothing.</summary>
    public async Task<PostOutcome> CheckAsync(Guid agentId, Guid gcId, IReadOnlyList<Guid> toAgentIds, CancellationToken ct)
    {
        if (directory is null || sink is null)
        {
            return new PostOutcome(PostStatus.Unavailable);
        }

        var roster = await directory.LoadAsync(gcId, ct).ConfigureAwait(false);
        if (roster.ActiveMembers.All(m => m.PrincipalId != agentId))
        {
            return new PostOutcome(PostStatus.NotAMember);
        }

        var handles = new List<string>();
        foreach (var target in toAgentIds.Distinct().Where(t => t != agentId))
        {
            var member = roster.ActiveMembers.FirstOrDefault(m => m.PrincipalId == target);
            if (member is null)
            {
                return new PostOutcome(PostStatus.TargetNotAMember);
            }

            if (string.IsNullOrWhiteSpace(member.Handle))
            {
                return new PostOutcome(PostStatus.NoHandle);
            }

            handles.Add(member.Handle);
        }

        return new PostOutcome(PostStatus.Posted, 0, handles);
    }

    /// <summary>Posts <paramref name="text"/> in <paramref name="gcId"/>, pinging <paramref name="toAgentIds"/>.</summary>
    public async Task<PostOutcome> PostAsync(
        Guid agentId, Guid turnId, Guid gcId, IReadOnlyList<Guid> toAgentIds, string text, IReadOnlyList<AgentPostRef> refs,
        AgentPostOrigin origin, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0', StringComparison.Ordinal))
        {
            return new PostOutcome(PostStatus.InvalidMessage);
        }

        var check = await CheckAsync(agentId, gcId, toAgentIds, ct).ConfigureAwait(false);
        if (check.Status != PostStatus.Posted)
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
        if (Encoding.UTF8.GetByteCount(body) > options.MaxMessageBytes)
        {
            return new PostOutcome(PostStatus.InvalidMessage);
        }

        try
        {
            var result = await sink!.PostWithRefsAsync(agentId, turnId, gcId.ToString("D"), body, origin, refs, ct).ConfigureAwait(false);
            return new PostOutcome(PostStatus.Posted, result.Seq, handles);
        }
        catch (AgentPostRefusedException)
        {
            return new PostOutcome(PostStatus.Refused);
        }
    }
}
