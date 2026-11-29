
namespace Bazaar.Server.GitHub.Processing;

/// <summary>One claimed <c>github_delivery</c> row.</summary>
/// <param name="Attempts">The attempt count including this claim (1 on the first try).</param>
public sealed record ClaimedDelivery(string Source, string DeliveryId, string EventType, string? PayloadJson, DateTimeOffset ReceivedAt, int Attempts);

/// <summary>The unprocessed-delivery queue over <c>github_delivery</c> (doc 21). Safe for several server instances.</summary>
public interface IGitHubDeliveryInbox
{
    /// <summary>
    /// Claims up to <paramref name="limit"/> unprocessed webhook rows that are due, oldest first. A claimed row is invisible to other
    /// claimers until <paramref name="lease"/> passes, so a crashed instance's rows come back.
    /// </summary>
    Task<IReadOnlyList<ClaimedDelivery>> ClaimAsync(int limit, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>The sink accepted the delivery (or it was an ignored event type): sets <c>processed_at</c>.</summary>
    Task CompleteAsync(string source, string deliveryId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The sink failed: the row stays unprocessed and is claimable again at <paramref name="retryAt"/>.</summary>
    Task RetryLaterAsync(string source, string deliveryId, DateTimeOffset retryAt, CancellationToken cancellationToken);

    /// <summary>The row can never be processed: sets <c>processed_at</c> and records <paramref name="reason"/>.</summary>
    Task PoisonAsync(string source, string deliveryId, DateTimeOffset now, string reason, CancellationToken cancellationToken);
}
