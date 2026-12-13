using System.Globalization;
using System.Text;
using Bazaar.Server.Council.Service;
using Bazaar.Server.GcPing;

namespace Bazaar.Server.Council.GcLine;

/// <summary>
/// Builds the visible line of a round (docs/design/10, "Visible vote line" [PROPOSED]). The line holds the motion, the options, the deadline and a
/// real mention of each eligible voter. It never holds a ballot, a tally or the name of a voter who has voted.
/// </summary>
internal static class CouncilVoteLine
{
    private const int MaxSubjectLength = 200;

    /// <summary>The idempotency key of the line: one per vote and phase.</summary>
    public static string Key(Guid voteId, BallotPhase phase) =>
        $"council-vote:{voteId:D}:{(phase == BallotPhase.Independent ? "independent" : "followup")}";

    /// <summary>The line as typed parts. Voter ids that are not agent ids are skipped (they cannot be mentioned).</summary>
    public static IReadOnlyList<PingPart> Parts(CouncilVoteAnnouncement a)
    {
        var parts = new List<PingPart>
        {
            PingPart.Text(a.Phase == BallotPhase.Independent ? "vote open " : "vote follow-up open "),
        };
        var first = true;
        foreach (var voter in a.VoterIds)
        {
            if (!Guid.TryParse(voter, out var agentId))
            {
                continue;
            }

            parts.Add(PingPart.Text(first ? string.Empty : " "));
            parts.Add(PingPart.Mention(agentId, "an agent"));
            first = false;
        }

        var text = new StringBuilder(": ").Append(Subject(a.SubjectRef));
        if (a.Options.Count > 0)
        {
            text.Append(" (options: ").AppendJoin(" / ", a.Options.Select(Subject)).Append(')');
        }

        text.Append(". Ballots are sealed until the reveal; cast yours with council.cast_ballot before ")
            .Append(a.DeadlineAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture))
            .Append('.');
        parts.Add(PingPart.Text(text.ToString()));
        return parts;
    }

    /// <summary>One line of plain text: control characters become spaces and the length is capped.</summary>
    internal static string Subject(string value)
    {
        var clean = new string([.. value.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return clean.Length <= MaxSubjectLength ? clean : string.Concat(clean.AsSpan(0, MaxSubjectLength - 1), "…");
    }
}
