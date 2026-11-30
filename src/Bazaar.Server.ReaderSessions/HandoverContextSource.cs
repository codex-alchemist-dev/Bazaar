using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Server.ReaderSessions;

/// <summary>
/// Puts the agent's undelivered hand-overs into its turn context (doc 15, "Hand-over rows and delivery"; doc 06 "Context assembly").
/// This is how a reader's output reaches an actor: validated fields in a delimited, labelled data block, never the raw external text.
/// The items sit in the inbox section, so they are verbatim and unbudgeted, and the section's taint stays clean (a hand-over carries no
/// taint sources, Q2 default). It reads through <see cref="IActorHandoverDelivery"/> only.
/// </summary>
public sealed class HandoverContextSource(IActorHandoverDelivery delivery, int maxPerTurn = 8) : IContextSource
{
    /// <summary>After the GC backread, so the data block follows the thread that woke the agent.</summary>
    public int Order => ContextSourceOrder.GcBackread + 50;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var delivered = await delivery.DeliverPendingAsync(request.AgentId.ToString("D"), maxPerTurn, cancellationToken).ConfigureAwait(false);
        return [.. delivered.Select(d => new ContextSourceItem(d.HandoverId.ToString("D"), "handover", d.Text, ContextSection.Inbox))];
    }
}
