using System.Globalization;
using System.Text;
using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>What became of the wrap-up turn before a handover note (docs/design/09, "Home GC and wrap-up turn").</summary>
public enum WrapUpOutcome
{
    /// <summary>No wrap-up turn was run: no open card, or switched off.</summary>
    Skipped,

    /// <summary>The wrap-up turn ran and finished.</summary>
    Ran,

    /// <summary>The wrap-up turn did not finish in time and the item was withdrawn.</summary>
    TimedOut,
}

/// <summary>
/// The fixed templates of the handover note and the daily plan (docs/design/09, "Handover note and daily plan"). Pure: the same cards
/// give the same text. Card titles are board text, written by owners and agents, and are shown quoted; nothing here is a permission grant.
/// </summary>
public static class HandoverText
{
    /// <summary>The note's last line when no wrap-up turn ran.</summary>
    public const string SkippedLine = "No wrap-up turn was run (no open card, or switched off). The server does not push work in progress or move cards.";

    /// <summary>The note's last line when the wrap-up turn ran.</summary>
    public const string RanLine = "A wrap-up turn ran before this note. The cards above are as the board shows them after it.";

    /// <summary>The note's last line for a timed-out wrap-up turn.</summary>
    public static string TimedOutLine(int minutes) =>
        $"The wrap-up turn timed out after {minutes.ToString(CultureInfo.InvariantCulture)} minute(s). The cards above are as the board shows them.";

    /// <summary>The line that closes a note for <paramref name="outcome"/>.</summary>
    public static string WrapUpLine(WrapUpOutcome outcome, int maxMinutes) => outcome switch
    {
        WrapUpOutcome.Ran => RanLine,
        WrapUpOutcome.TimedOut => TimedOutLine(maxMinutes),
        _ => SkippedLine,
    };

    /// <summary>Builds the handover note.</summary>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="at">When the drain ended.</param>
    /// <param name="cards">The open cards in <see cref="HandoverCardOrder"/> order.</param>
    /// <param name="pendingInbox">Inbox items still pending; they are kept.</param>
    /// <param name="maxCards">Most cards listed.</param>
    /// <param name="wrapUp">What became of the wrap-up turn.</param>
    /// <param name="wrapUpMinutes">The wrap-up wait limit, for the timed-out line.</param>
    public static string Note(string agentName, DateTimeOffset at, IReadOnlyList<HandoverCard> cards, int pendingInbox, int maxCards, WrapUpOutcome wrapUp = WrapUpOutcome.Skipped, int wrapUpMinutes = 10)
    {
        var sb = new StringBuilder();
        sb.Append("Handover note for ").Append(agentName).Append(" at ").Append(Stamp(at)).AppendLine(".");
        AppendCards(sb, cards, maxCards);
        AppendBlocked(sb, cards);
        sb.Append("Inbox: ").Append(pendingInbox.ToString(CultureInfo.InvariantCulture)).AppendLine(" item(s) still pending; they are kept for the next shift.");
        sb.Append("Next step: ").AppendLine(Next(cards, "pick up"));
        sb.Append(WrapUpLine(wrapUp, wrapUpMinutes));
        return sb.ToString();
    }

    /// <summary>Builds the daily plan.</summary>
    public static string Plan(string agentName, DateTimeOffset at, IReadOnlyList<HandoverCard> cards, int pendingInbox, int maxCards)
    {
        var sb = new StringBuilder();
        sb.Append("Daily plan for ").Append(agentName).Append(", shift start ").Append(Stamp(at)).AppendLine(".");
        AppendCards(sb, cards, maxCards);
        AppendBlocked(sb, cards);
        sb.Append("Inbox: ").Append(pendingInbox.ToString(CultureInfo.InvariantCulture)).AppendLine(" item(s) waiting.");
        sb.Append("Start with: ").Append(Next(cards, "start"));
        return sb.ToString();
    }

    /// <summary>The instruction of the wrap-up turn: the open cards and what to do before resting.</summary>
    public static string WrapUpInstruction(IReadOnlyList<HandoverCard> cards, int maxCards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var sb = new StringBuilder("Your shift is ending and you rest after this turn. ");
        AppendCards(sb, cards, maxCards);
        sb.Append("Before you rest: push work in progress to your branch, move your own cards to the right column or leave a note on them, and start nothing new. Then stop.");
        return sb.ToString();
    }

    /// <summary>The first card to work on: the first In progress card, else the first Review, Ready or Backlog card, else nothing.</summary>
    public static string Next(IReadOnlyList<HandoverCard> cards, string verb)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count == 0)
        {
            return "nothing open.";
        }

        var first = cards[0];
        var lead = first.State == TaskState.InProgress ? "continue" : verb;
        return $"{lead} \"{Clean(first.Title)}\" ({StateName(first.State)}, card {first.Id:D}).";
    }

    /// <summary>The column name shown to readers.</summary>
    public static string StateName(TaskState state) => state switch
    {
        TaskState.InProgress => "In progress",
        _ => state.ToString(),
    };

    private static void AppendCards(StringBuilder sb, IReadOnlyList<HandoverCard> cards, int maxCards)
    {
        if (cards.Count == 0)
        {
            sb.AppendLine("Open cards: none.");
            return;
        }

        sb.Append("Open cards (").Append(cards.Count.ToString(CultureInfo.InvariantCulture)).AppendLine("):");
        foreach (var card in cards.Take(maxCards))
        {
            sb.Append("- \"").Append(Clean(card.Title)).Append("\" (").Append(StateName(card.State)).Append(", card ").Append(card.Id.ToString("D")).AppendLine(")");
        }

        if (cards.Count > maxCards)
        {
            sb.Append("and ").Append((cards.Count - maxCards).ToString(CultureInfo.InvariantCulture)).AppendLine(" more.");
        }
    }

    private static void AppendBlocked(StringBuilder sb, IReadOnlyList<HandoverCard> cards)
    {
        var blocked = cards.Where(c => c.OpenBlockerTitles.Count > 0).ToList();
        if (blocked.Count == 0)
        {
            return;
        }

        sb.AppendLine("Blocked:");
        foreach (var card in blocked)
        {
            sb.Append("- \"").Append(Clean(card.Title)).Append("\" waits on ")
                .AppendLine(string.Join(", ", card.OpenBlockerTitles.Select(t => $"\"{Clean(t)}\"")));
        }
    }

    private static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    // A title is one line in the note: line breaks and quotes would break the layout.
    private static string Clean(string title) => title.ReplaceLineEndings(" ").Replace('"', '\'').Trim();
}
