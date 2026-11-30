using Bazaar.Server.GcReactions.Abstractions;

namespace Bazaar.Server.GcReactions;

/// <summary>[PROPOSED] Cuts a <c>(target, seq)</c>-ordered read of at most <c>cap + 1</c> events into whole messages for one reply.</summary>
public static class ReactionPaging
{
    /// <summary>
    /// <paramref name="page"/> was read with a limit of <paramref name="cap"/> + 1. When it holds no more than <paramref name="cap"/>
    /// rows the answer is complete (next is null). Otherwise the trailing message, which may be cut, is dropped and next is the last
    /// whole message kept. When nothing whole is left, rows is empty and next is the one oversized message, for the caller to read in full.
    /// </summary>
    public static (IReadOnlyList<ReactionEventRow> Rows, long? NextAfterN) Trim(IReadOnlyList<ReactionEventRow> page, int cap)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Count <= cap)
            return (page, null);

        var cutTarget = page[cap].TargetN;
        var kept = page.Take(cap).TakeWhile(r => r.TargetN != cutTarget).ToList();
        if (kept.Count == 0)
            return (kept, cutTarget);
        return (kept, kept[^1].TargetN);
    }
}
