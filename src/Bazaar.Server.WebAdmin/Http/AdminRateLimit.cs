using Bazaar.Server.RateLimits;

namespace Bazaar.Server.WebAdmin.Http;

/// <summary>The panel's own rate-limit bucket (doc 51 section 5; doc 32 section 7).</summary>
public static class AdminRateLimit
{
    public const string Bucket = "admin";

    /// <summary>
    /// Default quota for every non-asset request under <c>/admin</c>, counted per remote address. The value is a configurable default
    /// (PROPOSED, doc 51 section 5): the setting key is not registered yet, like the other shared policies.
    /// </summary>
    public static readonly RateLimitPolicy Policy = new(Bucket, 120, TimeSpan.FromMinutes(1), RateLimitScope.Installation, "webadmin.rate.requests_per_minute");
}
