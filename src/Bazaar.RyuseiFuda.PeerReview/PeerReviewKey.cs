using System.Globalization;

namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>The GC client message id of a review request: <c>peer-review:&lt;card id&gt;:&lt;card version&gt;</c>. It is the only record that a card was asked.</summary>
public static class PeerReviewKey
{
    /// <summary>The key prefix.</summary>
    public const string Prefix = "peer-review:";

    /// <summary>Builds the key.</summary>
    public static string Build(Guid taskId, long version) => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{taskId:D}:{version}");

    /// <summary>The key of the <paramref name="n"/>th reminder to the reviewer currently asked, <c>peer-review:&lt;card&gt;:&lt;version&gt;:again:&lt;reviewer index&gt;:&lt;n&gt;</c>.</summary>
    public static string Reminder(Guid taskId, long version, int reviewerIndex, int n) => string.Create(CultureInfo.InvariantCulture, $"{Build(taskId, version)}:again:{reviewerIndex}:{n}");

    /// <summary>The key of the request to the <paramref name="reviewerIndex"/>th reviewer (the first is <see cref="Build"/>).</summary>
    public static string Reassigned(Guid taskId, long version, int reviewerIndex) => string.Create(CultureInfo.InvariantCulture, $"{Build(taskId, version)}:reviewer:{reviewerIndex}");
}
