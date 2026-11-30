namespace Bazaar.Resilience;

/// <summary>How a client's calls are judged: a short request with a body, or a long stream with no total deadline.</summary>
public enum HttpResilienceMode
{
    /// <summary>The whole call, headers and body, must finish inside <see cref="HttpResilienceProfile.TotalTimeout"/>.</summary>
    Request = 0,

    /// <summary>
    /// No total deadline. The response headers must arrive inside <see cref="HttpResilienceProfile.AttemptTimeout"/> (time to first
    /// byte: an SSE server flushes headers with its first event), and the body may be quiet for at most
    /// <see cref="HttpResilienceProfile.IdleTimeout"/> between reads.
    /// </summary>
    Streaming = 1,
}

/// <summary>Which calls that are not idempotent may be retried.</summary>
public enum NonIdempotentRetry
{
    /// <summary>Never. A POST without an idempotency key is sent once (the shipped default).</summary>
    Never = 0,

    /// <summary>
    /// Only when the upstream provably did not process the call: the connection was never made, or the upstream answered 429
    /// (it refused before doing the work).
    /// </summary>
    NotProcessedOnly = 1,
}

/// <summary>
/// One client's resilience settings (doc 05 "Outbound resilience"). Every number is operator-configurable under
/// <c>Bazaar:Resilience:&lt;client&gt;</c> (setting keys <c>resilience.&lt;client&gt;.*</c>). Values that would switch a guard off or
/// loosen it past <see cref="HttpResilienceFloor"/> are clamped, so a bad setting tightens back to the floor and never opens a hole.
/// </summary>
public sealed class HttpResilienceProfile
{
    /// <summary>Request or stream. Fixed by the code that registers the client, not by settings.</summary>
    public HttpResilienceMode Mode { get; set; } = HttpResilienceMode.Request;

    /// <summary>Total time for the whole call, every attempt and delay included, until the response is read (Request mode).</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Time one attempt may take to produce response headers (Streaming mode: time to first byte).</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Longest quiet gap between two reads of a response body. Zero turns it off.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Retries after the first attempt. Zero turns retries off.</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>First retry delay. Each later delay doubles, up to <see cref="MaxDelay"/>.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Longest single retry delay, also the cap on an upstream <c>Retry-After</c>.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Jitter, 0 to 1. The delay is drawn uniformly from <c>[delay * (1 - jitter), delay]</c>.</summary>
    public double Jitter { get; set; } = 0.5;

    /// <summary>Which non-idempotent calls may retry. Idempotent methods and calls with an idempotency key always may.</summary>
    public NonIdempotentRetry NonIdempotent { get; set; } = NonIdempotentRetry.Never;

    /// <summary>The request header that marks a call as safe to repeat.</summary>
    public string IdempotencyKeyHeader { get; set; } = "Idempotency-Key";

    /// <summary>Share of failed calls in the sampling window, 0 to 1, that opens the breaker.</summary>
    public double BreakerFailureRatio { get; set; } = 0.5;

    /// <summary>Calls the sampling window must hold before the breaker may open.</summary>
    public int BreakerMinimumThroughput { get; set; } = 5;

    /// <summary>The window the failure ratio is measured over.</summary>
    public TimeSpan BreakerSamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long an open breaker rejects calls before one probe is let through. Zero turns the breaker off.</summary>
    public TimeSpan BreakerBreakDuration { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Calls in flight at once for this client. Zero means no cap.</summary>
    public int MaxConcurrency { get; set; } = 32;

    /// <summary>How long a call may wait for a free slot before it is rejected.</summary>
    public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Shipped default for an API client: short calls, jittered retries of safe calls, a breaker, a cap of 32.</summary>
    public static HttpResilienceProfile Api() => new();

    /// <summary>Shipped default for a health or reachability probe: one quick try, no retry, a short deadline.</summary>
    public static HttpResilienceProfile Probe() => new()
    {
        TotalTimeout = TimeSpan.FromSeconds(10),
        AttemptTimeout = TimeSpan.FromSeconds(5),
        IdleTimeout = TimeSpan.FromSeconds(5),
        MaxRetries = 0,
        MaxConcurrency = 16,
    };

    /// <summary>
    /// Shipped default for a model call that streams: no total deadline, two minutes to the first byte, 60 s between chunks, and a
    /// retry before the first byte only when the upstream never processed the call.
    /// </summary>
    public static HttpResilienceProfile Llm() => new()
    {
        Mode = HttpResilienceMode.Streaming,
        AttemptTimeout = TimeSpan.FromSeconds(120),
        IdleTimeout = TimeSpan.FromSeconds(60),
        MaxRetries = 2,
        NonIdempotent = NonIdempotentRetry.NotProcessedOnly,
        BreakerMinimumThroughput = 10,
        MaxConcurrency = 128,
        QueueTimeout = TimeSpan.FromSeconds(30),
    };

    /// <summary>Shipped default for a push or webhook delivery to a third party: one retry, a 30 s deadline, no redirect help.</summary>
    public static HttpResilienceProfile Push() => new()
    {
        TotalTimeout = TimeSpan.FromSeconds(30),
        AttemptTimeout = TimeSpan.FromSeconds(10),
        IdleTimeout = TimeSpan.FromSeconds(10),
        MaxRetries = 1,
        MaxConcurrency = 64,
    };

    /// <summary>A copy, so a registration default is never edited through a bound option.</summary>
    public HttpResilienceProfile Clone() => (HttpResilienceProfile)MemberwiseClone();
}

/// <summary>The security floor for <see cref="HttpResilienceProfile"/>: settings may tighten these, never loosen them.</summary>
public static class HttpResilienceFloor
{
    /// <summary>Longest total timeout any client may be given.</summary>
    public static readonly TimeSpan MaxTotalTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Longest time to headers.</summary>
    public static readonly TimeSpan MaxAttemptTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Longest idle gap on a body.</summary>
    public static readonly TimeSpan MaxIdleTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Most retries.</summary>
    public const int MaxRetriesCeiling = 10;

    /// <summary>Largest concurrency cap. A cap of zero (none) is replaced by this.</summary>
    public const int MaxConcurrencyCeiling = 1024;

    /// <summary>Longest wait for a slot.</summary>
    public static readonly TimeSpan MaxQueueTimeout = TimeSpan.FromMinutes(2);

    /// <summary>A copy of <paramref name="p"/> with every value inside the floor.</summary>
    public static HttpResilienceProfile Clamp(HttpResilienceProfile p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var c = p.Clone();
        c.TotalTimeout = Bound(c.TotalTimeout, MaxTotalTimeout);
        c.AttemptTimeout = Bound(c.AttemptTimeout, MaxAttemptTimeout);
        c.IdleTimeout = c.IdleTimeout <= TimeSpan.Zero ? TimeSpan.Zero : Bound(c.IdleTimeout, MaxIdleTimeout);
        c.MaxRetries = Math.Clamp(c.MaxRetries, 0, MaxRetriesCeiling);
        c.BaseDelay = c.BaseDelay < TimeSpan.Zero ? TimeSpan.Zero : c.BaseDelay;
        c.MaxDelay = c.MaxDelay < c.BaseDelay ? c.BaseDelay : c.MaxDelay;
        c.Jitter = double.IsNaN(c.Jitter) ? 0.5 : Math.Clamp(c.Jitter, 0, 1);
        c.BreakerFailureRatio = double.IsNaN(c.BreakerFailureRatio) ? 0.5 : Math.Clamp(c.BreakerFailureRatio, 0.01, 1);
        c.BreakerMinimumThroughput = Math.Max(1, c.BreakerMinimumThroughput);
        c.BreakerSamplingDuration = c.BreakerSamplingDuration <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : c.BreakerSamplingDuration;
        c.BreakerBreakDuration = c.BreakerBreakDuration < TimeSpan.Zero ? TimeSpan.Zero : c.BreakerBreakDuration;
        c.MaxConcurrency = c.MaxConcurrency <= 0 ? MaxConcurrencyCeiling : Math.Min(c.MaxConcurrency, MaxConcurrencyCeiling);
        c.QueueTimeout = c.QueueTimeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : Bound(c.QueueTimeout, MaxQueueTimeout);
        if (string.IsNullOrWhiteSpace(c.IdempotencyKeyHeader))
        {
            c.IdempotencyKeyHeader = "Idempotency-Key";
        }

        return c;
    }

    private static TimeSpan Bound(TimeSpan value, TimeSpan max) =>
        value <= TimeSpan.Zero || value > max ? max : value;
}
