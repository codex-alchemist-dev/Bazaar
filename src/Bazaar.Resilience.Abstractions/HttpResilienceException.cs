using System.Net;

namespace Bazaar.Resilience;

/// <summary>Why the resilience layer refused or gave up on a call.</summary>
public enum HttpResilienceFailure
{
    /// <summary>An attempt or the whole call ran past its deadline.</summary>
    TimedOut = 0,

    /// <summary>The breaker for this upstream is open; no call was made.</summary>
    CircuitOpen = 1,

    /// <summary>No concurrency slot became free in time; no call was made.</summary>
    Rejected = 2,

    /// <summary>The response body went quiet for longer than the idle timeout.</summary>
    Idle = 3,
}

/// <summary>
/// Thrown by the resilience layer. It is an <see cref="HttpRequestException"/>, so callers that already handle a failed upstream
/// call need no new catch. The caller's own cancellation is never wrapped: it still surfaces as <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class HttpResilienceException : HttpRequestException
{
    public HttpResilienceException(HttpResilienceFailure failure, string client, string message, Exception? inner = null)
        : base(message, inner, statusCode: failure == HttpResilienceFailure.CircuitOpen ? HttpStatusCode.ServiceUnavailable : null)
    {
        Failure = failure;
        Client = client;
    }

    /// <summary>Why the call failed.</summary>
    public HttpResilienceFailure Failure { get; }

    /// <summary>The client name the call belonged to.</summary>
    public string Client { get; }
}
