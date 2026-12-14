using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Jobs.Tests;

/// <summary>The host no longer runs jobs one at a time with the library defaults (weekly audit Y12).</summary>
public sealed class JobsTuningTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    private sealed class Handler(string kind, Func<CancellationToken, Task>? run = null, TimeSpan? timeout = null) : IJobHandler
    {
        public string Kind => kind;

        public TimeSpan? Timeout => timeout;

        public Task HandleAsync(JobRecord job, CancellationToken ct) => run is null ? Task.CompletedTask : run(ct);
    }

    private static readonly JobRecord _job = new(1, "x", null, 1, "{}");

    [Fact]
    public void Defaults_run_four_jobs_at_once_and_keep_the_library_timeout()
    {
        var tuning = JobsTuning.From(Config());
        var options = tuning.Apply(new JobPollerOptions());

        Assert.Equal(4, options.MaxConcurrency);
        Assert.Equal(new JobPollerOptions().DefaultHandlerTimeout, options.DefaultHandlerTimeout);
    }

    [Fact]
    public void Settings_change_concurrency_and_the_default_timeout_and_zero_means_no_limit()
    {
        var options = JobsTuning.From(Config(("Bazaar:Jobs:MaxConcurrency", "8"), ("Bazaar:Jobs:HandlerTimeoutMinutes", "5"))).Apply(new JobPollerOptions());
        Assert.Equal(8, options.MaxConcurrency);
        Assert.Equal(TimeSpan.FromMinutes(5), options.DefaultHandlerTimeout);

        Assert.Null(JobsTuning.From(Config(("Bazaar:Jobs:HandlerTimeoutMinutes", "0"))).Apply(new JobPollerOptions()).DefaultHandlerTimeout);
    }

    [Theory]
    [InlineData("Bazaar:Jobs:MaxConcurrency", "0")]
    [InlineData("Bazaar:Jobs:HandlerTimeoutMinutes", "-1")]
    [InlineData("Bazaar:Jobs:Kinds:x:MaxConcurrency", "0")]
    [InlineData("Bazaar:Jobs:Kinds:x:TimeoutSeconds", "0")]
    public void A_value_that_cannot_work_throws_at_startup(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => JobsTuning.From(Config((key, value))));

    [Fact]
    public void A_kind_timeout_replaces_the_handlers_and_other_kinds_pass_through()
    {
        var tuning = JobsTuning.From(Config(("Bazaar:Jobs:Kinds:slow:TimeoutSeconds", "90")));
        var wrapped = tuning.Wrap([new Handler("slow", timeout: TimeSpan.FromHours(1)), new Handler("other", timeout: TimeSpan.FromMinutes(2))]).ToDictionary(h => h.Kind);

        Assert.Equal(TimeSpan.FromSeconds(90), wrapped["slow"].Timeout);
        Assert.Equal(TimeSpan.FromMinutes(2), wrapped["other"].Timeout);
    }

    [Fact]
    public async Task A_kind_cap_keeps_that_kind_to_its_limit_while_another_kind_still_runs()
    {
        var tuning = JobsTuning.From(Config(("Bazaar:Jobs:Kinds:heavy:MaxConcurrency", "1")));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        var peak = 0;
        var otherRan = false;
        var heavy = new Handler("heavy", async ct =>
        {
            var now = Interlocked.Increment(ref running);
            peak = Math.Max(peak, now);
            await release.Task.WaitAsync(ct);
            Interlocked.Decrement(ref running);
        });
        var other = new Handler("other", _ =>
        {
            otherRan = true;
            return Task.CompletedTask;
        });
        var wrapped = tuning.Wrap([heavy, other]).ToDictionary(h => h.Kind);
        var ct = TestContext.Current.CancellationToken;

        var first = wrapped["heavy"].HandleAsync(_job, ct);
        var second = wrapped["heavy"].HandleAsync(_job, ct);
        await wrapped["other"].HandleAsync(_job, ct);
        await Task.Delay(50, ct);
        Assert.Equal(1, running);
        Assert.True(otherRan);

        release.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(1, peak);
    }

    [Fact]
    public void The_component_registers_a_poller_with_the_tuned_options()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddSingleton<IJobStore>(new NoStore());
        new JobsComponent().AddServices(services, Config(("Bazaar:Jobs:MaxConcurrency", "6")));
        using var provider = services.BuildServiceProvider();

        Assert.Equal(6, provider.GetRequiredService<JobPoller>().Options.MaxConcurrency);
    }

    private sealed class NoStore : IJobStore
    {
        public Task<long?> EnqueueAsync(string kind, string payloadJson, DateTimeOffset? runAt = null, string? dedupeKey = null, CancellationToken ct = default) => Task.FromResult<long?>(1);

        public Task<int> FailExhaustedAsync(int maxAttempts, CancellationToken ct = default) => Task.FromResult(0);

        public Task<IReadOnlyList<JobRecord>> ClaimDueAsync(string owner, TimeSpan lease, int batchSize, IReadOnlyCollection<long> excludeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<JobRecord>>([]);

        public Task<bool> ExtendLeaseAsync(long id, string owner, TimeSpan lease, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> CompleteAsync(long id, string owner, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> FailAsync(long id, string owner, int maxAttempts, TimeSpan retryDelay, string errorMessage, CancellationToken ct = default) => Task.FromResult(true);

        public Task<JobState?> GetAsync(long id, CancellationToken ct = default) => Task.FromResult<JobState?>(null);
    }
}
