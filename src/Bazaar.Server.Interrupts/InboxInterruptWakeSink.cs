using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;

namespace Bazaar.Server.Interrupts;

/// <summary>
/// The interrupt wake producer (doc 06 "Wake model", doc 24). A pushed frame becomes one <c>interrupt</c> inbox row for the agent,
/// written through <see cref="IInboxStore"/> (Agents.Abstractions). The dedupe key is the frame id, so a repeated call writes
/// nothing. The row carries ids only, never the reason text.
/// </summary>
public sealed class InboxInterruptWakeSink(IInboxStore inbox) : IInterruptWakeSink
{
    /// <inheritdoc />
    public async Task OnPushedAsync(InterruptFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        await inbox.EnqueueAsync(
            new InboxEnqueue(
                frame.AgentId,
                InboxKind.Interrupt,
                (short)InboxPriority.Rank(InboxKind.Interrupt),
                GcId: frame.GcId,
                SourceRef: $"interrupt:{frame.Id:D}"),
            cancellationToken).ConfigureAwait(false);
    }
}
