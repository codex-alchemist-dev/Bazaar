using System.Globalization;
using System.Text;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Server.GcDigest;

/// <summary>
/// Tells a digest turn which GCs have activity it has not seen (doc 06 "Wake model", WP2). The inbox items of kind
/// <c>gc_digest</c> that woke the turn are batched per GC with <see cref="DigestBatcher"/>, and the block lists each GC with the
/// sequence range and the message count. Ids and numbers only, never message text; the messages themselves arrive through the
/// agent-context reader, which hides quarantined events. A turn with no digest item gets nothing.
/// </summary>
public sealed class DigestContextSource : IContextSource
{
    /// <inheritdoc />
    public int Order => ContextSourceOrder.GcBackread + 5;

    /// <inheritdoc />
    public Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InboxRefs is not { Count: > 0 } refs)
            return Task.FromResult<IReadOnlyList<ContextSourceItem>>([]);

        var candidates = refs
            .Where(r => r.Kind == InboxKind.GcDigest && r.GcId is not null)
            .Select(r => new InboxCandidate(Guid.Empty, request.AgentId, r.Kind, r.GcId, r.GcSeq, DateTimeOffset.UnixEpoch));
        var ranges = DigestBatcher.Batch(candidates);
        if (ranges.Count == 0)
            return Task.FromResult<IReadOnlyList<ContextSourceItem>>([]);

        var text = new StringBuilder(request.Profile == HarnessProfile.Freehand
            ? "New activity since your last digest:"
            : "New activity since your last digest (read the GC if it concerns you; you need not reply):");
        foreach (var range in ranges)
        {
            text.Append("\n- GC ").Append(range.GcId.ToString("D"))
                .Append(": ").Append(range.Count.ToString(CultureInfo.InvariantCulture)).Append(" message(s), seq ")
                .Append(range.FirstSeq.ToString(CultureInfo.InvariantCulture)).Append('-').Append(range.LastSeq.ToString(CultureInfo.InvariantCulture));
        }

        return Task.FromResult<IReadOnlyList<ContextSourceItem>>(
            [new ContextSourceItem("gc-digest", ranges.Count.ToString(CultureInfo.InvariantCulture), text.ToString(), ContextSection.Inbox)]);
    }
}
