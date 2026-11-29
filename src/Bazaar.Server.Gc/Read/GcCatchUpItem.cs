namespace Bazaar.Server.Gc.Read;

/// <summary>What one GC holds for a viewer who has not read it yet (docs/design/01, "What happened while I was away").</summary>
/// <param name="GcId">The group chat.</param>
/// <param name="HeadSeq">The GC's last assigned seq.</param>
/// <param name="LastReadSeq">The viewer's read position in the GC (0 when the viewer has never read it).</param>
/// <param name="UnreadEvents">Events after <paramref name="LastReadSeq"/> that the viewer did not write.</param>
/// <param name="UnreadMentions">Mentions of the viewer after <paramref name="LastReadSeq"/>.</param>
public sealed record GcCatchUpItem(Guid GcId, long HeadSeq, long LastReadSeq, long UnreadEvents, long UnreadMentions);
