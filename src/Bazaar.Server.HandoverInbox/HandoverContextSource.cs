using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.ReaderSessions;

namespace Bazaar.Server.HandoverInbox;

/// <summary>
/// Puts the data block of each accepted hand-over that woke the turn into the turn's inbox section (doc 15, doc 06 "Context
/// assembly"). The block comes from <see cref="IActorHandoverDelivery"/>, the only path from a reader to an actor, so the text is
/// validated fields only and the taint stays clean. A refused delivery adds a one-line note with the reason and no payload. With
/// no delivery service (the reader-sessions module is absent) the source adds nothing, and the module degrades.
/// </summary>
public sealed class HandoverContextSource(IActorHandoverDelivery? delivery) : IContextSource
{
    /// <inheritdoc />
    public int Order => ContextSourceOrder.GcBackread + 10;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (delivery is null || request.InboxRefs is not { Count: > 0 } refs)
            return [];

        var items = new List<ContextSourceItem>();
        foreach (var item in refs.Where(r => r.Kind == InboxKind.Handover))
        {
            if (item.SourceRef is not { } sourceRef
                || !sourceRef.StartsWith(InboxHandoverNotifier.RefPrefix, StringComparison.Ordinal)
                || !Guid.TryParse(sourceRef.AsSpan(InboxHandoverNotifier.RefPrefix.Length), out var handoverId))
                continue;

            var result = await delivery.DeliverAsync(handoverId, request.AgentId.ToString("D"), cancellationToken).ConfigureAwait(false);
            items.Add(result switch
            {
                ActorHandoverDeliveryResult.Delivered d => new ContextSourceItem(handoverId.ToString("D"), d.SchemaId, d.Text, ContextSection.Inbox),
                ActorHandoverDeliveryResult.Refused r => new ContextSourceItem(
                    handoverId.ToString("D"), "refused", $"(hand-over {handoverId:D} was not delivered: {r.Reason})", ContextSection.Inbox),
                _ => throw new InvalidOperationException("Unknown hand-over delivery result."),
            });
        }

        return items;
    }
}
