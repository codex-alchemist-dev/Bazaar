namespace Bazaar.Client.OfflineSync.Tests;

public sealed class OfflineReplaySchedulerTests
{
    private static readonly OfflineReplayOptions _plain = new()
    {
        Interval = TimeSpan.FromMinutes(5),
        InitialBackoff = TimeSpan.FromSeconds(30),
        MaxBackoff = TimeSpan.FromMinutes(15),
        Jitter = 0.2,
    };

    private static OfflineReplayResult Result(OfflineReplayStatus status) => new(status, 0, 0);

    [Fact]
    public void Wait_after_a_drained_run_is_the_interval_and_failures_back_off_to_the_cap()
    {
        var scheduler = new OfflineReplayScheduler(_ => Task.FromResult(Result(OfflineReplayStatus.Drained)), _plain, random: () => 0.5);

        Assert.Equal(TimeSpan.FromMinutes(5), scheduler.NextWait(OfflineReplayStatus.Drained, 0));
        Assert.Equal(TimeSpan.FromSeconds(30), scheduler.NextWait(OfflineReplayStatus.Offline, 0));
        Assert.Equal(TimeSpan.FromSeconds(60), scheduler.NextWait(OfflineReplayStatus.Offline, 1));
        Assert.Equal(TimeSpan.FromSeconds(240), scheduler.NextWait(OfflineReplayStatus.Stalled, 3));
        Assert.Equal(TimeSpan.FromMinutes(15), scheduler.NextWait(OfflineReplayStatus.WaitingForModule, 30));
    }

    [Theory]
    [InlineData(0.0, 0.8)]
    [InlineData(0.5, 1.0)]
    [InlineData(0.999999, 1.2)]
    public void Jitter_spreads_the_wait_within_the_configured_fraction(double random, double factor)
    {
        var scheduler = new OfflineReplayScheduler(_ => Task.FromResult(Result(OfflineReplayStatus.Drained)), _plain, random: () => random);

        var wait = scheduler.NextWait(OfflineReplayStatus.Drained, 0);

        Assert.Equal(TimeSpan.FromMinutes(5).TotalSeconds * factor, wait.TotalSeconds, 0.01);
    }

    [Fact]
    public void Options_cannot_be_loosened_below_the_floors()
    {
        var options = new OfflineReplayOptions { Interval = TimeSpan.FromSeconds(1), InitialBackoff = TimeSpan.Zero, MaxBackoff = TimeSpan.Zero, Jitter = 9 }.Normalized();

        Assert.Equal(OfflineReplayOptions.MinimumInterval, options.Interval);
        Assert.Equal(OfflineReplayOptions.MinimumInterval, options.InitialBackoff);
        Assert.True(options.MaxBackoff >= options.Interval);
        Assert.Equal(0.5, options.Jitter);
    }

    [Fact]
    public void Settings_read_from_the_lookup_and_bad_values_keep_the_defaults()
    {
        var set = new Dictionary<string, string>
        {
            ["BAZAAR_OFFLINE_REPLAY"] = "false",
            ["BAZAAR_OFFLINE_REPLAY_INTERVAL_SECONDS"] = "120",
            ["BAZAAR_OFFLINE_REPLAY_MAX_BACKOFF_SECONDS"] = "nonsense",
        };

        var options = OfflineReplayOptions.FromSettings(k => set.GetValueOrDefault(k));
        var defaults = OfflineReplayOptions.FromSettings(_ => null);

        Assert.False(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(120), options.Interval);
        Assert.Equal(TimeSpan.FromMinutes(15), options.MaxBackoff);
        Assert.True(defaults.Enabled);
        Assert.Equal(TimeSpan.FromMinutes(5), defaults.Interval);
    }

    [Fact]
    public async Task The_loop_runs_at_start_then_after_each_wait_and_a_poke_cuts_the_wait_short()
    {
        var runs = 0;
        var waits = new List<TimeSpan>();
        var gate = new SemaphoreSlim(0);
        var scheduler = new OfflineReplayScheduler(
            _ =>
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(Result(OfflineReplayStatus.Offline));
            },
            _plain,
            random: () => 0.5,
            delay: async (wait, ct) =>
            {
                waits.Add(wait);
                gate.Release();
                await Task.Delay(Timeout.Infinite, ct);
            });

        scheduler.Start();
        await gate.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref runs));
        scheduler.Poke();
        await gate.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await scheduler.DisposeAsync();

        Assert.Equal(2, Volatile.Read(ref runs));
        // The poke reset the backoff, so both waits are the first backoff step.
        Assert.Equal([TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)], waits);
    }

    [Fact]
    public async Task A_disabled_scheduler_never_runs()
    {
        var runs = 0;
        var scheduler = new OfflineReplayScheduler(
            _ =>
            {
                runs++;
                return Task.FromResult(Result(OfflineReplayStatus.Drained));
            },
            _plain with { Enabled = false });

        scheduler.Start();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        await scheduler.DisposeAsync();

        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task A_run_that_throws_is_logged_and_retried_with_backoff()
    {
        var log = new List<string>();
        var gate = new SemaphoreSlim(0);
        var scheduler = new OfflineReplayScheduler(
            _ => throw new IOException("disk"),
            _plain,
            log.Add,
            random: () => 0.5,
            delay: async (_, ct) =>
            {
                gate.Release();
                await Task.Delay(Timeout.Infinite, ct);
            });

        scheduler.Start();
        await gate.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await scheduler.DisposeAsync();

        Assert.Contains(log, l => l.Contains("disk", StringComparison.Ordinal));
    }
}
