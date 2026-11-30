using System.Net;
using System.Net.Sockets;
using Bazaar.Resilience;

namespace Bazaar.Resilience;

/// <summary>
/// The guard chain around one named client, outermost first: concurrency gate, total deadline, retry with jitter, breaker, attempt
/// timeout, then the real handler. The response body is wrapped so an idle upstream ends the read and the gate slot is given back.
/// </summary>
public sealed class ResilientHandler : DelegatingHandler
{
    private const long _maxBufferedBody = 16 * 1024 * 1024;

    private static readonly HashSet<string> _idempotentMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET", "HEAD", "OPTIONS", "PUT", "DELETE", "TRACE",
    };

    private readonly string _client;
    private readonly Func<HttpResilienceProfile> _profile;
    private readonly ResilienceRegistry _registry;
    private readonly Func<double>? _random;

    /// <param name="client">The client name, used in errors and as the breaker and gate key.</param>
    /// <param name="profile">Read on every call, so a changed setting applies at once. The floor is applied on top.</param>
    /// <param name="registry">The shared breaker and gate state.</param>
    /// <param name="random">The jitter source, 0 up to 1; null uses the registry's.</param>
    public ResilientHandler(string client, Func<HttpResilienceProfile> profile, ResilienceRegistry registry, Func<double>? random = null)
    {
        _client = client;
        _profile = profile;
        _registry = registry;
        _random = random;
    }

    private TimeProvider Time => _registry.Time;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var profile = HttpResilienceFloor.Clamp(_profile());
        var gate = _registry.Gate(_client, profile.MaxConcurrency);
        if (!await gate.WaitAsync(profile.QueueTimeout, Time, cancellationToken).ConfigureAwait(false))
        {
            throw new HttpResilienceException(
                HttpResilienceFailure.Rejected, _client, $"'{_client}' already has {profile.MaxConcurrency} calls in flight.");
        }

        var handedOver = false;
        try
        {
            var response = await SendGuardedAsync(request, profile, cancellationToken).ConfigureAwait(false);
            var content = response.Content;
            response.Content = new GuardedHttpContent(
                content, _client, profile.IdleTimeout, Time, () => ReleaseGate(gate));
            handedOver = true;
            return response;
        }
        finally
        {
            if (!handedOver)
            {
                ReleaseGate(gate);
            }
        }
    }

    private static void ReleaseGate(SemaphoreSlim gate)
    {
        try
        {
            gate.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already given back; the slot count must never exceed its cap.
        }
    }

    private async Task<HttpResponseMessage> SendGuardedAsync(
        HttpRequestMessage request, HttpResilienceProfile profile, CancellationToken cancellationToken)
    {
        using var total = profile.Mode == HttpResilienceMode.Request
            ? new CancellationTokenSource(profile.TotalTimeout, Time)
            : new CancellationTokenSource();
        using var outer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, total.Token);

        var upstream = request.RequestUri is { } uri ? uri.Authority : "unknown";
        var breaker = _registry.Breaker(_client, upstream);
        var retryable = IsRetryable(request, profile);
        var canClone = true;
        byte[]? body = null;
        if (profile.MaxRetries > 0 && request.Content is { } content
            && (retryable || profile.NonIdempotent == NonIdempotentRetry.NotProcessedOnly))
        {
            if ((content.Headers.ContentLength is { } len && len <= _maxBufferedBody) || content is ByteArrayContent or StringContent)
            {
                body = await content.ReadAsByteArrayAsync(outer.Token).ConfigureAwait(false);
            }
            else
            {
                canClone = false; // A one-shot stream cannot be sent twice.
            }
        }

        var attempt = 0;
        while (true)
        {
            attempt++;
            if (!breaker.TryAcquire(profile, out var probe))
            {
                throw new HttpResilienceException(
                    HttpResilienceFailure.CircuitOpen, _client, $"The breaker for '{_client}' to {upstream} is open.");
            }

            var message = attempt == 1 ? request : await CloneAsync(request, body, outer.Token).ConfigureAwait(false);
            using var attemptTimer = new CancellationTokenSource(profile.AttemptTimeout, Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(outer.Token, attemptTimer.Token);

            HttpResponseMessage? response = null;
            Exception? failure = null;
            try
            {
                response = await base.SendAsync(message, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Report(breaker, profile, ok: true, probe, upstream); // The caller gave up; not the upstream's fault.
                throw;
            }
            catch (OperationCanceledException) when (total.IsCancellationRequested)
            {
                Report(breaker, profile, ok: false, probe, upstream);
                throw new HttpResilienceException(
                    HttpResilienceFailure.TimedOut, _client,
                    $"The call to '{_client}' ran past its total timeout of {profile.TotalTimeout.TotalSeconds:0.#} s.");
            }
            catch (OperationCanceledException ex) when (attemptTimer.IsCancellationRequested)
            {
                failure = new HttpResilienceException(
                    HttpResilienceFailure.TimedOut, _client,
                    $"The call to '{_client}' got no response in {profile.AttemptTimeout.TotalSeconds:0.#} s.", ex);
            }
            catch (HttpRequestException ex)
            {
                failure = ex;
            }

            var failed = failure is not null || IsServerFailure(response!.StatusCode);
            Report(breaker, profile, ok: !failed, probe, upstream);

            var again = canClone && attempt <= profile.MaxRetries && ShouldRetry(retryable, request, profile, failure, response);
            if (!again)
            {
                if (failure is not null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }

                return response!;
            }

            var delay = Delay(profile, attempt, response);
            response?.Dispose();
            if (total.Token.IsCancellationRequested || (profile.Mode == HttpResilienceMode.Request && delay >= profile.TotalTimeout))
            {
                throw new HttpResilienceException(
                    HttpResilienceFailure.TimedOut, _client, $"The call to '{_client}' ran out of time between retries.");
            }

            try
            {
                await Task.Delay(delay, Time, outer.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new HttpResilienceException(
                    HttpResilienceFailure.TimedOut, _client, $"The call to '{_client}' ran out of time between retries.");
            }
        }
    }

    private void Report(ResilienceBreaker breaker, HttpResilienceProfile profile, bool ok, bool probe, string upstream)
    {
        if (breaker.Record(profile, ok, probe) is { } changed)
        {
            _registry.Changed(_client, upstream, changed);
        }
    }

    private static bool IsServerFailure(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout || (int)status >= 500;

    private static bool IsRetryableStatus(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    /// <summary>The call itself is safe to repeat: idempotent method, idempotency key, or the caller said so.</summary>
    private static bool IsRetryable(HttpRequestMessage request, HttpResilienceProfile profile)
    {
        if (request.Options.TryGetValue(HttpResilienceRequestOptions.Repeatable, out var declared))
        {
            return declared;
        }

        return _idempotentMethods.Contains(request.Method.Method)
            || request.Headers.Contains(profile.IdempotencyKeyHeader);
    }

    /// <summary>A non-idempotent call may still retry when the upstream provably never did the work.</summary>
    private static bool CanRetryUnprocessed(
        HttpRequestMessage request, HttpResilienceProfile profile, Exception? failure, HttpResponseMessage? response)
    {
        if (profile.NonIdempotent != NonIdempotentRetry.NotProcessedOnly
            || (request.Options.TryGetValue(HttpResilienceRequestOptions.Repeatable, out var declared) && !declared))
        {
            return false;
        }

        if (response is { StatusCode: HttpStatusCode.TooManyRequests })
        {
            return true;
        }

        return failure is HttpRequestException
        {
            HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError
            or HttpRequestError.ProxyTunnelError
        }
            || failure?.InnerException is SocketException
            {
                SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound or SocketError.HostUnreachable or SocketError.NetworkUnreachable,
            };
    }

    private static bool ShouldRetry(
        bool retryable, HttpRequestMessage request, HttpResilienceProfile profile, Exception? failure, HttpResponseMessage? response)
    {
        if (failure is not null)
        {
            return retryable || CanRetryUnprocessed(request, profile, failure, response);
        }

        return response is not null && IsRetryableStatus(response.StatusCode)
            && (retryable || CanRetryUnprocessed(request, profile, null, response));
    }

    private TimeSpan Delay(HttpResilienceProfile profile, int attempt, HttpResponseMessage? response)
    {
        var exp = profile.BaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
        var capped = Math.Min(exp, profile.MaxDelay.TotalMilliseconds);
        var jittered = capped * (1 - (profile.Jitter * (_random?.Invoke() ?? _registry.Random())));
        var floor = RetryAfter(response, Time.GetUtcNow());
        var ms = Math.Min(Math.Max(jittered, floor?.TotalMilliseconds ?? 0), profile.MaxDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(Math.Max(0, ms));
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage? response, DateTimeOffset now)
    {
        var header = response?.Headers.RetryAfter;
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta;
        }

        return header.Date is { } date && date > now ? date - now : null;
    }

    private static async Task<HttpRequestMessage> CloneAsync(HttpRequestMessage source, byte[]? body, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var clone = new HttpRequestMessage(source.Method, source.RequestUri)
        {
            Version = source.Version,
            VersionPolicy = source.VersionPolicy,
        };
        foreach (var h in source.Headers)
        {
            clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        foreach (var option in source.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        if (source.Content is not null && body is not null)
        {
            var content = new ByteArrayContent(body);
            content.Headers.Clear();
            foreach (var h in source.Content.Headers)
            {
                content.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            clone.Content = content;
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return clone;
    }
}

/// <summary>Waits for a slot with a time-provider deadline, so tests drive the queue with a fake clock.</summary>
internal static class SemaphoreTimeExtensions
{
    public static async Task<bool> WaitAsync(this SemaphoreSlim gate, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        if (gate.Wait(0, CancellationToken.None))
        {
            return true;
        }

        using var timer = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            await gate.WaitAsync(linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
