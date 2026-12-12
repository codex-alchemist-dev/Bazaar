using System.Globalization;

namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>The GC client message id of a review request: <c>peer-review:&lt;card id&gt;:&lt;card version&gt;</c>. It is the only record that a card was asked.</summary>
public static class PeerReviewKey
{
    /// <summary>The key prefix.</summary>
    public const string Prefix = "peer-review:";

    /// <summary>Builds the key.</summary>
    public static string Build(Guid taskId, long version) => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{taskId:D}:{version}");
}
