using Bazaar.Resilience;

namespace Bazaar.Resilience;

/// <summary>
/// The one place Bazaar builds an <see cref="HttpClient"/> outside the client factory (the architecture test allows
/// <c>new HttpClient(</c> nowhere else). Use it where no dependency injection is at hand: client apps, one-off tools and the
/// client-side test seam. Server modules use <c>AddBazaarHttpClient</c> instead, which the operator can tune.
/// </summary>
public static class ResilientHttpClient
{
    private static readonly ResilienceRegistry _shared = new();

    /// <summary>The primary handler used when a caller passes none: pooled connections are recycled so DNS changes are seen.</summary>
    public static SocketsHttpHandler DefaultHandler() => new() { PooledConnectionLifetime = TimeSpan.FromMinutes(5) };

    /// <summary>A client whose calls carry the guard chain of <paramref name="profile"/> (the floor is applied on top).</summary>
    /// <param name="name">The client name: the breaker and gate key, and the name in failures.</param>
    /// <param name="profile">The profile; a copy is taken, so later edits do not leak in.</param>
    /// <param name="inner">The real handler (certificate pinning, a proxy, a fake in tests). Null uses <see cref="DefaultHandler"/>.</param>
    /// <param name="baseAddress">An optional base address.</param>
    /// <param name="registry">Breaker and gate state to share; null uses one process-wide registry.</param>
    /// <param name="disposeHandler">Whether disposing the client disposes <paramref name="inner"/>.</param>
    public static HttpClient Create(
        string name,
        HttpResilienceProfile profile,
        HttpMessageHandler? inner = null,
        Uri? baseAddress = null,
        ResilienceRegistry? registry = null,
        bool disposeHandler = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(profile);
        var clamped = HttpResilienceFloor.Clamp(profile);
        var guard = new ResilientHandler(name, () => clamped, registry ?? _shared) { InnerHandler = inner ?? DefaultHandler() };
        return new HttpClient(guard, disposeHandler)
        {
            BaseAddress = baseAddress,
            Timeout = clamped.Mode == HttpResilienceMode.Streaming ? Timeout.InfiniteTimeSpan : clamped.TotalTimeout,
        };
    }
}
