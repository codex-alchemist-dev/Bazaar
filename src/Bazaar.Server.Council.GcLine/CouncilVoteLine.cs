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

    /// <summary>The idempotency key of a result line: one per vote and stage.</summary>
    public static string Key(Guid voteId, CouncilVoteStage stage) => $"council-vote:{voteId:D}:{stage.ToString().ToLowerInvariant()}";

    /// <summary>
    /// The result line as typed parts (doc 10, "Visible vote result"). It holds the outcome and the counts, which the reveal makes public, and a mention of the
    /// proposer; never a voter's choice or reasoning.
    /// </summary>
    public static IReadOnlyList<PingPart> Parts(CouncilVoteResult r)
    {
        var parts = new List<PingPart>
        {
            PingPart.Text(r.Stage switch
            {
                CouncilVoteStage.Revealed => "vote result ",
                CouncilVoteStage.Decided => "vote decided ",
                _ => "vote escalated to the owner ",
            }),
        };
        if (Guid.TryParse(r.ProposerId, out var proposer))
        {
            parts.Add(PingPart.Mention(proposer, "the proposer"));
        }

        var text = new StringBuilder(": ").Append(Subject(r.SubjectRef));
        switch (r.Stage)
        {
            case CouncilVoteStage.Revealed:
                text.Append(" - ballots revealed: ").Append(Counts(r.Counts)).Append(". Reasons are in the log.");
                break;
            case CouncilVoteStage.Decided:
                text.Append(" - ").Append(Subject(r.Choice ?? "no choice")).Append(" (").Append(Counts(r.Counts)).Append("), by ")
                    .Append(r.DecidedBy == "owner" ? "the owner's decision." : "the tally.");
                break;
            default:
                text.Append(" (").Append((r.EscalationReason ?? "no decisive result").Replace('_', ' ')).Append(").");
                break;
        }

        parts.Add(PingPart.Text(text.ToString()));
        return parts;
    }

    private static string Counts(IReadOnlyDictionary<string, int> counts) =>
        counts.Count == 0 ? "no ballots" : string.Join(" / ", counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{Subject(c.Key)} {c.Value}"));
}
