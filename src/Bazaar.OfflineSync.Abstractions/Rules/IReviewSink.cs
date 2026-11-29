namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>Receives review items opened by merge rules.</summary>
public interface IReviewSink
{
    /// <summary>Opens a review item.</summary>
    ValueTask OpenAsync(ReviewItem item, CancellationToken cancellationToken);
}
