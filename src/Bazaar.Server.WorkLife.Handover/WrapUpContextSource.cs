using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// Puts the wrap-up instruction into the inbox section of the turn the wrap-up item woke (docs/design/09, "Home GC and wrap-up turn"): the
/// agent's open cards and what to do before it rests. The server grants no tool for it; the agent uses the tools it already holds.
/// </summary>
public sealed class WrapUpContextSource(IHandoverCardSource cards, HandoverOptions options) : IContextSource
{
    /// <summary>The item kind label in the context.</summary>
    public const string ItemKind = "shift_wrap_up";

    /// <inheritdoc />
    public int Order => ContextSourceOrder.GcBackread + 6;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.InboxRefs is not { Count: > 0 } refs)
        {
            return [];
        }

        var items = new List<ContextSourceItem>();
        foreach (var item in refs.Where(r => r.Kind == InboxKind.WrapUp))
        {
            var open = HandoverCardOrder.Sort(await cards.ListOpenAsync(request.AgentId, cancellationToken).ConfigureAwait(false));
            items.Add(new ContextSourceItem(
                item.SourceRef ?? "wrap-up",
                ItemKind,
                HandoverText.WrapUpInstruction(open, options.MaxCards),
                ContextSection.Inbox));
        }

        return items;
    }
}
