using Bazaar.Server.Gc.Mentions;

namespace Bazaar.Server.Agents.Turns.Posting;

/// <summary>The result of scanning one agent post for mentions.</summary>
/// <param name="Spans">One span per recognised "@handle", in text order. Offsets are UTF-16 code units and cover the "@".</param>
/// <param name="Broadcasts">The broadcast handles found, "here" or "all", in text order, without the "@". Never spans.</param>
public sealed record AgentMentionScan(IReadOnlyList<MentionSpan> Spans, IReadOnlyList<string> Broadcasts);

/// <summary>
/// Finds "@handle" mentions in an agent's text (pure, no I/O). The spans it returns still go through
/// <see cref="MentionValidator"/> before anything is written.
/// </summary>
/// <remarks>
/// Rules: a mention starts at "@" that is at the start of the text or follows whitespace or opening punctuation, so "a@b" is not
/// one. The handle is the longest candidate that matches exactly (ordinal, case-insensitive) and is followed by the end of the
/// text, whitespace or punctuation. Text inside a Markdown code span or fenced code block is not scanned. "@here" and "@all" are
/// broadcasts: they are reported in <see cref="AgentMentionScan.Broadcasts"/> and never become spans, and they win over a member
/// with the same handle. Unknown handles produce nothing.
/// </remarks>
public static class AgentMentionParser
{
    /// <summary>Scans <paramref name="text"/> for mentions of <paramref name="members"/> and for broadcasts.</summary>
    /// <param name="text">The agent's post text.</param>
    /// <param name="members">The candidate members. Only their handles are matched.</param>
    public static AgentMentionScan Scan(string text, IEnumerable<GcMentionMember> members)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(members);

        var candidates = members.Where(m => !string.IsNullOrEmpty(m.Handle)).ToList();
        var inCode = MentionText.CodeMask(text);
        var spans = new List<MentionSpan>();
        var broadcasts = new List<string>();

        var i = 0;
        while (i < text.Length)
        {
            if (text[i] != '@' || inCode[i] || (i > 0 && !MentionText.StartsMention(text[i - 1])))
            {
                i++;
                continue;
            }

            var handleStart = i + 1;
            if (MentionText.BroadcastAt(text, handleStart) is { } broadcast)
            {
                broadcasts.Add(broadcast);
                i = handleStart + broadcast.Length;
                continue;
            }

            var match = LongestMemberAt(text, handleStart, candidates);
            if (match is null)
            {
                i++;
                continue;
            }

            spans.Add(new MentionSpan(i, 1 + match.Handle.Length, match.PrincipalId));
            i = handleStart + match.Handle.Length;
        }

        return new AgentMentionScan(spans, broadcasts);
    }

    private static GcMentionMember? LongestMemberAt(string text, int handleStart, List<GcMentionMember> candidates)
    {
        GcMentionMember? best = null;
        foreach (var candidate in candidates)
        {
            if (!MentionText.Matches(text, handleStart, candidate.Handle) || !MentionText.EndsHandle(text, handleStart + candidate.Handle.Length))
                continue;
            if (best is null || candidate.Handle.Length > best.Handle.Length)
                best = candidate;
        }

        return best;
    }
}
