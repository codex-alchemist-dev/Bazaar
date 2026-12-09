#pragma warning disable xUnit1051 // Time is driven by a fake clock; the calls under test take their own tokens.
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Resilience.Tests;

public sealed class ResilienceTests
{
    private static ScriptedHandler Script(FakeTimeProvider t, Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> step) =>
        new(step) { Time = t };

    [Fact]
    public async Task A_slow_upstream_times_out_on_each_attempt_then_fails_with_a_timeout()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, ct) => Rig.Hang(ct));
        var rig = new Rig(h, time, Rig.Quick(p => p.MaxRetries = 2));
        var start = time.GetUtcNow();

        var ex = await Assert.ThrowsAsync<HttpResilienceException>(() => rig.Drive(rig.Client.GetAsync("a")));

        Assert.Equal(HttpResilienceFailure.TimedOut, ex.Failure);
        Assert.Equal(3, h.Calls); // first attempt plus two retries
        Assert.True(time.GetUtcNow() - start >= TimeSpan.FromSeconds(30)); // three 10 s attempts, plus the jittered delays
    }

    [Fact]
    public async Task A_503_is_retried_after_a_jittered_delay_and_the_second_answer_wins()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (n, _, _) => n == 1 ? ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable) : ScriptedHandler.Status(HttpStatusCode.OK));
        var rig = new Rig(h, time, Rig.Quick());
        rig.Registry.Random = () => 1.0; // the most jitter: delay = base * (1 - 0.5)

        var response = await rig.Drive(rig.Client.GetAsync("a"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, h.Calls);
        var gap = h.At[1] - h.At[0];
        Assert.InRange(gap, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500)); // 0.5 s delay, one half-second tick of slack
    }

    [Fact]
    public async Task The_delay_stays_inside_the_jitter_band_for_every_random_draw()
    {
        foreach (var draw in new[] { 0.0, 0.5, 1.0 })
        {
            var time = new FakeTimeProvider();
            var h = Script(time, (n, _, _) => n == 1 ? ScriptedHandler.Status(HttpStatusCode.BadGateway) : ScriptedHandler.Status(HttpStatusCode.OK));
            var rig = new Rig(h, time, Rig.Quick(p => p.Jitter = 0.4));
            rig.Registry.Random = () => draw;

            await rig.Drive(rig.Client.GetAsync("a"));

            var gap = (h.At[1] - h.At[0]).TotalMilliseconds;
            Assert.InRange(gap, 600 - 1, 1000 + 500); // [base*(1-jitter), base] plus one tick
        }
    }

    [Fact]
    public async Task Retry_After_is_honoured_but_capped_at_the_max_delay()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (n, _, _) =>
        {
            if (n > 1)
            {
                return ScriptedHandler.Status(HttpStatusCode.OK);
            }

            var r = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("x") };
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(r);
        });
        var rig = new Rig(h, time, Rig.Quick(p => p.MaxDelay = TimeSpan.FromSeconds(4)));

        await rig.Drive(rig.Client.GetAsync("a"));

        Assert.InRange(h.At[1] - h.At[0], TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_connection_reset_is_retried_for_a_get()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (n, _, _) => n < 3 ? throw ScriptedHandler.Reset() : ScriptedHandler.Status(HttpStatusCode.OK));
        var rig = new Rig(h, time, Rig.Quick());

        var response = await rig.Drive(rig.Client.GetAsync("a"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, h.Calls);
    }

    [Fact]
    public async Task A_post_without_an_idempotency_key_is_sent_once()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, _) => ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable));
        var rig = new Rig(h, time, Rig.Quick());

        var response = await rig.Drive(rig.Client.PostAsync("a", new StringContent("body")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, h.Calls);
    }

    [Fact]
    public async Task A_post_with_an_idempotency_key_is_retried_and_resends_the_same_body()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (n, _, _) => n == 1 ? ScriptedHandler.Status(HttpStatusCode.GatewayTimeout) : ScriptedHandler.Status(HttpStatusCode.OK));
        var rig = new Rig(h, time, Rig.Quick());
        using var request = new HttpRequestMessage(HttpMethod.Post, "a") { Content = new StringContent("payload") };
        request.Headers.Add("Idempotency-Key", "k1");

        var response = await rig.Drive(rig.Client.SendAsync(request));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["payload", "payload"], h.Bodies);
    }

    [Fact]
    public async Task A_post_retries_only_when_never_processed_if_the_profile_allows_it()
    {
        var time = new FakeTimeProvider();
        var refused = new HttpRequestException("refused", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));
        var h = Script(time, (n, _, _) => n == 1 ? throw refused : ScriptedHandler.Status(HttpStatusCode.OK));
        var rig = new Rig(h, time, Rig.Quick(p => p.NonIdempotent = NonIdempotentRetry.NotProcessedOnly));

        var ok = await rig.Drive(rig.Client.PostAsync("a", new StringContent("b")));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, h.Calls);

        var time2 = new FakeTimeProvider();
        var reset = Script(time2, (_, _, _) => throw ScriptedHandler.Reset());
        var rig2 = new Rig(reset, time2, Rig.Quick(p => p.NonIdempotent = NonIdempotentRetry.NotProcessedOnly));
        await Assert.ThrowsAsync<HttpRequestException>(() => rig2.Drive(rig2.Client.PostAsync("a", new StringContent("b"))));
        Assert.Equal(1, reset.Calls); // a reset may have followed processing, so it is not repeated
    }

    [Fact]
    public async Task The_breaker_opens_rejects_probes_and_closes()
    {
        var time = new FakeTimeProvider();
        var healthy = false;
        var h = Script(time, (_, _, _) => healthy ? ScriptedHandler.Status(HttpStatusCode.OK) : throw ScriptedHandler.Reset());
        var rig = new Rig(h, time, Rig.Quick(p =>
        {
            p.MaxRetries = 0;
            p.BreakerMinimumThroughput = 3;
            p.BreakerFailureRatio = 0.5;
        }));

        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => rig.Client.GetAsync("a"));
        }

        Assert.Equal("Open", rig.Provider.GetRequiredService<IHttpResilienceState>().Breakers().Single().State);
        var callsWhenOpen = h.Calls;
        var open = await Assert.ThrowsAsync<HttpResilienceException>(() => rig.Client.GetAsync("a"));
        Assert.Equal(HttpResilienceFailure.CircuitOpen, open.Failure);
        Assert.Equal(callsWhenOpen, h.Calls); // nothing reached the upstream

        // Half-open: a failing probe re-opens it.
        time.Advance(TimeSpan.FromSeconds(31));
        await Assert.ThrowsAsync<HttpRequestException>(() => rig.Client.GetAsync("a"));
        Assert.Equal(callsWhenOpen + 1, h.Calls);
        await Assert.ThrowsAsync<HttpResilienceException>(() => rig.Client.GetAsync("a"));

        // A succeeding probe closes it.
        time.Advance(TimeSpan.FromSeconds(31));
        healthy = true;
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.GetAsync("a")).StatusCode);
        Assert.Equal("Closed", rig.Provider.GetRequiredService<IHttpResilienceState>().Breakers().Single().State);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.GetAsync("a")).StatusCode);
    }

    [Fact]
    public async Task A_second_call_is_held_until_a_slot_frees_and_is_rejected_when_none_does()
    {
        var time = new FakeTimeProvider();
        var release = new TaskCompletionSource();
        var h = Script(time, async (_, _, _) =>
        {
            await release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("x") };
        });
        var rig = new Rig(h, time, Rig.Quick(p => p.MaxConcurrency = 1));

        var first = rig.Client.GetAsync("a");
        while (h.Calls == 0)
        {
            await Task.Delay(1);
        }

        var second = Assert.ThrowsAsync<HttpResilienceException>(() => rig.Drive(rig.Client.GetAsync("b")));
        var rejected = await second;
        Assert.Equal(HttpResilienceFailure.Rejected, rejected.Failure);

        release.SetResult();
        (await first).Dispose();
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.GetAsync("c")).StatusCode); // the slot came back
    }

    [Fact]
    public async Task A_streaming_body_that_goes_quiet_ends_with_an_idle_failure_and_frees_its_slot()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) }));
        var rig = new Rig(h, time, Rig.Quick(p =>
        {
            p.Mode = HttpResilienceMode.Streaming;
            p.MaxConcurrency = 1;
            p.IdleTimeout = TimeSpan.FromSeconds(5);
        }));

        using var response = await rig.Client.GetAsync("s", HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[4];
        Assert.Equal(4, await body.ReadAsync(buffer)); // the first chunk arrives
        var ex = await Assert.ThrowsAsync<HttpResilienceException>(() => rig.Drive(body.ReadAsync(buffer).AsTask()));

        Assert.Equal(HttpResilienceFailure.Idle, ex.Failure);
        Assert.Equal(HttpStatusCode.OK, (await rig.Client.GetAsync("again", HttpCompletionOption.ResponseHeadersRead)).StatusCode);
    }

    [Fact]
    public async Task A_streaming_call_has_no_total_deadline_but_headers_must_arrive_in_time()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, ct) => Rig.Hang(ct));
        var rig = new Rig(h, time, Rig.Quick(p =>
        {
            p.Mode = HttpResilienceMode.Streaming;
            p.MaxRetries = 0;
            p.TotalTimeout = TimeSpan.FromSeconds(1); // ignored in streaming
            p.AttemptTimeout = TimeSpan.FromSeconds(30);
        }));

        var ex = await Assert.ThrowsAsync<HttpResilienceException>(() => rig.Drive(rig.Client.GetAsync("s", HttpCompletionOption.ResponseHeadersRead)));

        Assert.Equal(HttpResilienceFailure.TimedOut, ex.Failure);
        Assert.True(h.At.Count == 1);
    }

    [Fact]
    public async Task The_callers_own_cancellation_is_not_wrapped_or_retried()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, ct) => Rig.Hang(ct));
        var rig = new Rig(h, time, Rig.Quick());
        using var cts = new CancellationTokenSource();

        var call = rig.Client.GetAsync("a", cts.Token);
        while (h.Calls == 0)
        {
            await Task.Delay(1);
        }

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(1, h.Calls);
    }

    [Fact]
    public async Task An_operator_override_changes_a_value_and_a_bad_value_is_clamped_not_fatal()
    {
        var time = new FakeTimeProvider();
        var h = Script(time, (_, _, _) => ScriptedHandler.Status(HttpStatusCode.ServiceUnavailable));
        var rig = new Rig(h, time, Rig.Quick(), new Dictionary<string, string?>
        {
            ["Bazaar:Resilience:t:MaxRetries"] = "1",
            ["Bazaar:Resilience:t:MaxConcurrency"] = "-5",
        });

        var response = await rig.Drive(rig.Client.GetAsync("a"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(2, h.Calls); // the override of one retry took effect
    }

    [Fact]
    public void Without_the_module_a_registered_client_still_gets_a_total_timeout()
    {
        var services = new ServiceCollection();
        services.AddBazaarHttpClient("bare", new HttpResilienceProfile { TotalTimeout = TimeSpan.FromSeconds(7) });
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("bare");

        Assert.Equal(TimeSpan.FromSeconds(7), client.Timeout);
    }

    [Fact]
    public void A_host_supplied_configuration_still_overrides_a_clients_defaults()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Resilience:bare:TotalTimeout"] = "00:00:09" })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddBazaarHttpClient("bare", new HttpResilienceProfile { TotalTimeout = TimeSpan.FromSeconds(7) });
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("bare");

        Assert.Equal(TimeSpan.FromSeconds(9), client.Timeout);
    }

    [Fact]
    public void The_floor_pulls_every_value_back_inside_its_limits()
    {
        var c = HttpResilienceFloor.Clamp(new HttpResilienceProfile
        {
            TotalTimeout = TimeSpan.FromDays(1),
            MaxRetries = 500,
            Jitter = 9,
            MaxConcurrency = 0,
            AttemptTimeout = TimeSpan.Zero,
        });

        Assert.Equal(HttpResilienceFloor.MaxTotalTimeout, c.TotalTimeout);
        Assert.Equal(HttpResilienceFloor.MaxRetriesCeiling, c.MaxRetries);
        Assert.Equal(1.0, c.Jitter);
        Assert.Equal(HttpResilienceFloor.MaxConcurrencyCeiling, c.MaxConcurrency);
        Assert.Equal(HttpResilienceFloor.MaxAttemptTimeout, c.AttemptTimeout);
    }

    private sealed class StallingStream : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                "data"u8.CopyTo(buffer.Span);
                return 4;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
