namespace Bazaar.Resilience;

/// <summary>Per-request switches a caller may set on <see cref="HttpRequestMessage.Options"/>.</summary>
public static class HttpResilienceRequestOptions
{
    /// <summary>
    /// <c>true</c> declares this call safe to repeat (for example a read-only POST), <c>false</c> forbids any retry. Unset means the
    /// method and the idempotency key decide.
    /// </summary>
    public static readonly HttpRequestOptionsKey<bool> Repeatable = new("Bazaar.Resilience.Repeatable");
}
