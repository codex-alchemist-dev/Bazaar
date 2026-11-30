using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;

namespace Bazaar.Server.HandoverInbox;

/// <summary>Writes the <c>handover</c> inbox item through <see cref="IInboxStore"/>. The dedupe key is the agent, the kind and the hand-over id.</summary>
public sealed class InboxHandoverNotifier(IInboxStore inbox) : IHandoverInbox
{
    /// <summary>The source-ref prefix; the rest is the hand-over id.</summary>
    public const string RefPrefix = "handover:";

    /// <inheritdoc />
    public Task<bool> NotifyAcceptedAsync(Guid handoverId, Guid actorAgentId, CancellationToken cancellationToken = default)
    {
        if (handoverId == Guid.Empty)
            throw new ArgumentException("A hand-over id is required.", nameof(handoverId));
        if (actorAgentId == Guid.Empty)
            throw new ArgumentException("An actor agent id is required.", nameof(actorAgentId));

        return inbox.EnqueueAsync(
            new InboxEnqueue(
                actorAgentId,
                InboxKind.Handover,
                (short)InboxPriority.Rank(InboxKind.Handover),
                SourceRef: RefPrefix + handoverId.ToString("D")),
            cancellationToken);
    }
}
