using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Wire;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Model;

namespace Bazaar.Server.GcDigest;

/// <summary>
/// Decides which agents a new GC message reaches, and how (doc 06 "Wake model", C08). Pure: no store, no clock.
/// <list type="bullet">
/// <item>A message by a human or the owner reaches every active agent member who is not mentioned (a mention has its own wake) as
/// one <c>gc_digest</c> row, due at the next digest.</item>
/// <item>In a DM the message wakes the agent now, as the mention/DM reason (doc 06: "Mention or DM wakes immediately").</item>
/// <item>An agent's message never writes a row, so agents cannot start a loop through the digest. Thinking, Ward, vent and
/// brainstorm GCs and archived GCs write none either.</item>
/// </list>
/// The dedupe key is <c>(agent, gc, seq, kind)</c>, so planning the same message twice writes once.
/// </summary>
public static class GcDigestPlanner
{
    private static readonly HashSet<string> _skippedTypes = new(StringComparer.Ordinal) { "thinking", "ward", "vent", "brainstorm" };

    /// <summary>Plans the inbox rows for one message.</summary>
    public static IReadOnlyList<InboxEnqueue> Plan(GcMembershipSnapshot snapshot, WireGcMessage message, DateTimeOffset now, DateTimeOffset digestAt)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(message);

        var gc = snapshot.Gc;
        if (gc.ArchivedAt is not null || message.Withdrawn || _skippedTypes.Contains(gc.TypeKey))
            return [];

        var active = snapshot.Members.Where(m => m.LeftSeq is null && m.Role == GcMemberRole.Member).ToList();
        var author = active.FirstOrDefault(m => m.PrincipalId == message.AuthorId);
        if (author is null || author.Kind == PrincipalKind.Agent)
            return [];

        var mentioned = message.Mentions.ToHashSet();
        var isDm = gc.TypeKey == "dm";
        var rows = new List<InboxEnqueue>();
        foreach (var member in active)
        {
            if (member.Kind != PrincipalKind.Agent || member.PrincipalId == message.AuthorId || mentioned.Contains(member.PrincipalId))
                continue;

            var kind = isDm ? InboxKind.Mention : InboxKind.GcDigest;
            rows.Add(new InboxEnqueue(
                member.PrincipalId,
                kind,
                (short)InboxPriority.Rank(kind),
                GcId: gc.GcId,
                GcSeq: message.N,
                DueAt: isDm ? now : digestAt));
        }

        return rows;
    }
}
