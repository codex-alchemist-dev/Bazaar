using System.Globalization;
using System.Text;

namespace Bazaar.Server.Constellation.MemoryLoop;

/// <summary>
/// Composes the episodic note of a finished turn (docs/design/08-memory-system.md section 4 and 7.1): a pointer to the GC the turn ran in plus a
/// short fact summary, with no model call. It holds ids, times and tool names only: no GC text and no tool arguments, so it carries nothing a
/// reader could be injected through. Pure.
/// </summary>
internal static class EpisodeNoteComposer
{
    /// <summary>The note title. No colon: the Vault index refuses a front matter title that has one.</summary>
    public static string Title(DateTimeOffset endedAt) =>
        "Turn ended " + endedAt.ToUniversalTime().ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>The note body.</summary>
    /// <param name="turnId">The turn.</param>
    /// <param name="endedAt">When it ended.</param>
    /// <param name="gcId">The GC the turn ran in, when the runtime reported one.</param>
    /// <param name="gcKind">The kind of that GC, as a word.</param>
    /// <param name="toolCounts">How many times each tool started, by tool name.</param>
    public static string Body(Guid turnId, DateTimeOffset endedAt, Guid? gcId, string? gcKind, IReadOnlyDictionary<string, int> toolCounts)
    {
        ArgumentNullException.ThrowIfNull(toolCounts);
        var body = new StringBuilder();
        body.Append("Turn ").Append(turnId.ToString("D")).Append(" ended ").Append(endedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)).Append(".\n");
        if (gcId is { } gc)
        {
            body.Append("GC: ").Append(gc.ToString("D"));
            if (!string.IsNullOrEmpty(gcKind))
            {
                body.Append(" (").Append(gcKind).Append(')');
            }

            body.Append(". Read the messages there for what was said and decided.\n");
        }

        if (toolCounts.Count == 0)
        {
            body.Append("Tools: none.\n");
        }
        else
        {
            body.Append("Tools: ")
                .Append(string.Join(", ", toolCounts.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key + " x" + t.Value.ToString(CultureInfo.InvariantCulture))))
                .Append(".\n");
        }

        return body.ToString();
    }
}
