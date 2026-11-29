namespace Bazaar.Http.RateLimiting;

/// <summary>
/// Per-principal rate bucket for the HTTP surface (doc 02 WP10). Implementations keep their own state, so wire traffic can never
/// spend an HTTP token.
/// </summary>
public interface IHttpRateLimiter
{
    /// <summary>Takes one token for <paramref name="principal"/>; false means rate limited, with the seconds to wait.</summary>
    bool TryAcquire(Guid principal, out int retryAfterSeconds);
}
