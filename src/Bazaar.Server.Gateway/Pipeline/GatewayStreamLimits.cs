namespace Bazaar.Server.Gateway.Pipeline;

/// <summary>
/// How long one attempt may stay silent (doc 05 "Outbound resilience"): <see cref="FirstEvent"/> before its first event, then at most
/// <see cref="Idle"/> between events. A breach ends the attempt with the retryable <c>timeout</c> failure, so the next candidate is
/// tried when nothing reached the caller yet. This guards every adapter, HTTP or not; the HTTP client adds its own deadlines below it.
/// </summary>
/// <param name="FirstEvent">Time to the first event.</param>
/// <param name="Idle">Longest gap between later events.</param>
public readonly record struct GatewayStreamLimits(TimeSpan FirstEvent, TimeSpan Idle)
{
    /// <summary>The shipped defaults: two minutes to the first event, one minute between events.</summary>
    public static GatewayStreamLimits Default { get; } = new(TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(60));

    /// <summary>The limits with each value inside 1 second to 1 hour; a zero or negative value counts as the default.</summary>
    public GatewayStreamLimits Clamped() => new(Bound(FirstEvent, Default.FirstEvent), Bound(Idle, Default.Idle));

    private static TimeSpan Bound(TimeSpan v, TimeSpan fallback) =>
        v <= TimeSpan.Zero ? fallback : v < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : v > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : v;
}
