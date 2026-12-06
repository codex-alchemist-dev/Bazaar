using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Resilience.Tests;

/// <summary>A scripted upstream: each call runs the next step, so a test says "slow, then 503, then 200".</summary>
internal sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _step;
    private int _calls;

    public ScriptedHandler(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> step) => _step = step;

    public int Calls => Volatile.Read(ref _calls);

    public List<DateTimeOffset> At { get; } = [];

    public List<string?> Bodies { get; } = [];

    public required TimeProvider Time { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var n = Interlocked.Increment(ref _calls);
        lock (At)
        {
            At.Add(Time.GetUtcNow());
        }

        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Bodies)
        {
            Bodies.Add(body);
        }

        return await _step(n, request, cancellationToken);
    }

    public static Task<HttpResponseMessage> Status(HttpStatusCode code) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent("x") });

    public static HttpRequestException Reset() =>
        new("reset", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset), HttpStatusCode.OK);
}

internal sealed class Rig
{
    public Rig(ScriptedHandler handler, FakeTimeProvider time, HttpResilienceProfile profile, Dictionary<string, string?>? config = null, string name = "t")
    {
        Time = time;
        Handler = handler;
        var cfg = new ConfigurationBuilder().AddInMemoryCollection(config ?? []).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(cfg);
        services.AddSingleton<TimeProvider>(time);
        services.AddBazaarResilience();
        services.AddBazaarHttpClient(name, profile, _ => handler);
        Provider = services.BuildServiceProvider();
        Registry = Provider.GetRequiredService<ResilienceRegistry>();
        Registry.Random = () => 0.0;
        Client = Provider.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        Client.BaseAddress = new Uri("http://upstream.test/");
    }

    public FakeTimeProvider Time { get; }

    public ScriptedHandler Handler { get; }

    public ServiceProvider Provider { get; }

    public ResilienceRegistry Registry { get; }

    public HttpClient Client { get; }

    /// <summary>Lets the fake clock run until the task ends, in half-second steps.</summary>
    public async Task<T> Drive<T>(Task<T> task)
    {
        for (var i = 0; i < 4000 && !task.IsCompleted; i++)
        {
            await Task.Delay(1);
            Time.Advance(TimeSpan.FromMilliseconds(500));
        }

        return await task;
    }

    public static HttpResilienceProfile Quick(Action<HttpResilienceProfile>? tweak = null)
    {
        var p = new HttpResilienceProfile
        {
            TotalTimeout = TimeSpan.FromMinutes(5),
            AttemptTimeout = TimeSpan.FromSeconds(10),
            IdleTimeout = TimeSpan.FromSeconds(10),
            MaxRetries = 3,
            BaseDelay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(8),
            Jitter = 0.5,
            BreakerMinimumThroughput = 100,
            BreakerBreakDuration = TimeSpan.FromSeconds(30),
            MaxConcurrency = 8,
            QueueTimeout = TimeSpan.FromSeconds(5),
        };
        tweak?.Invoke(p);
        return p;
    }

    public static Task<HttpResponseMessage> Hang(CancellationToken ct) =>
        Task.Delay(Timeout.Infinite, ct).ContinueWith<HttpResponseMessage>(_ => throw new OperationCanceledException(ct), TaskScheduler.Default);
}
