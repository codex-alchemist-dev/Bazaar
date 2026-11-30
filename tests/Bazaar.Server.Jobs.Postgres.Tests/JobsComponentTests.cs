using Cdax.Jobs;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Jobs.Tests;

public sealed class JobsComponentTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Store(bool throws = false) : IJobStore
    {
        public Task<long?> EnqueueAsync(string kind, string payloadJson, DateTimeOffset? runAt = null, string? dedupeKey = null, CancellationToken ct = default) => Task.FromResult<long?>(1);

        public Task<int> FailExhaustedAsync(int maxAttempts, CancellationToken ct = default) =>
            throws ? throw new InvalidOperationException("secret") : Task.FromResult(0);

        public Task<IReadOnlyList<JobRecord>> ClaimDueAsync(string owner, TimeSpan lease, int batchSize, IReadOnlyCollection<long> excludeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobRecord>>([]);

        public Task<bool> ExtendLeaseAsync(long id, string owner, TimeSpan lease, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> CompleteAsync(long id, string owner, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> FailAsync(long id, string owner, int maxAttempts, TimeSpan retryDelay, string errorMessage, CancellationToken ct = default) => Task.FromResult(true);

        public Task<JobState?> GetAsync(long id, CancellationToken ct = default) => Task.FromResult<JobState?>(null);
    }

    private static ServiceProvider Build(IJobStore store)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddSingleton(store);
        new JobsComponent().AddServices(services, new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    private static async Task PollOnceInBackgroundAsync(JobPoller poller, Func<bool> done)
    {
        using var cts = new CancellationTokenSource();
        Task run = poller.RunAsync(cts.Token);
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10, _ct);
        }

        await cts.CancelAsync();
        await run;
    }

    [Fact]
    public void The_manifest_is_a_provider_named_jobs()
    {
        Assert.Equal("jobs", new JobsComponent().Manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, new JobsComponent().Manifest.Kind);
    }


    [Fact]
    public async Task Before_the_first_poll_readiness_warns_and_never_passes()
    {
        await using ServiceProvider provider = Build(new Store());
        var health = provider.GetRequiredService<IModuleHealth>();

        var ready = await health.ReadinessAsync(_ct);

        Assert.Equal("jobs", health.ModuleId);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("poller", ready.Reason);
    }

    [Fact]
    public async Task After_a_good_poll_readiness_passes()
    {
        await using ServiceProvider provider = Build(new Store());
        var poller = provider.GetRequiredService<JobPoller>();
        await PollOnceInBackgroundAsync(poller, () => poller.LastGoodPollAt is not null);

        var ready = await provider.GetRequiredService<IModuleHealth>().ReadinessAsync(_ct);

        Assert.Equal(HealthStatus.Pass, ready.Status);
    }

    [Fact]
    public async Task A_failing_poller_fails_readiness_and_hides_the_message()
    {
        await using ServiceProvider provider = Build(new Store(throws: true));
        var poller = provider.GetRequiredService<JobPoller>();
        await PollOnceInBackgroundAsync(poller, () => poller.ConsecutivePollFailures > 0);

        var ready = await provider.GetRequiredService<IModuleHealth>().ReadinessAsync(_ct);

        Assert.Equal(HealthStatus.Fail, ready.Status);
        Assert.DoesNotContain("secret", ready.Reason);
    }
}
