using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Skimmer.Promotion;

namespace Bazaar.Server.Gc.Skimmer;

/// <summary>
/// The Skimmer's wake writer (doc 13, "Placement" step 5; doc 06, wake producers): one due-now <c>inbox_item</c> per wake, through
/// <see cref="IInboxStore"/> only. A mention or DM is the <c>mention</c> kind (the GC send path may have written the same row, and the dedupe
/// key (agent, gc, seq, kind) makes the second write a no-op). Every other reason is the <c>skimmer_promoted</c> kind [PROPOSED for the
/// critical, outage and forced reasons: doc 06 names one Skimmer wake reason]. The row carries ids only, never message text.
/// </summary>
public sealed class InboxPromotionSink(IInboxStore inbox, TimeProvider? time = null) : IPromotionSink
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public Task<bool> WakeAsync(PromotionWake wake, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wake);
        var kind = wake.Reason is PromotionReason.Mention or PromotionReason.Dm ? InboxKind.Mention : InboxKind.SkimmerPromoted;
        return inbox.EnqueueAsync(
            new InboxEnqueue(wake.AgentId, kind, (short)InboxPriority.Rank(kind), GcId: wake.GcId, GcSeq: wake.Seq, DueAt: _time.GetUtcNow()),
            ct);
    }
}
