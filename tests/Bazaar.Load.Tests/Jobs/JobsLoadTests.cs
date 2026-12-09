using System.Collections.Concurrent;
using System.Diagnostics;
using Bazaar.Load.Tests.Support;
using Bazaar.Server.Tests.Gc;
using Cdax.Jobs;
using Cdax.Jobs.Postgres;
using Npgsql;

namespace Bazaar.Load.Tests.Jobs;

/// <summary>
/// Load and chaos for the job queue (Module.Jobs, doc 03 "Background jobs") on real PostgreSQL: a backlog drained by several
/// pollers, a handler that runs longer than its lease, a handler that never returns, and database connections killed while
/// pollers run. Handlers must be idempotent (an expired lease runs a job again), so the invariant is "every job ends succeeded,
/// none is lost, and a healthy run executes each job exactly once".
/// </summary>
[Collection(SerialLoadRun.Name)]
public sealed class JobsLoadTests(GcDb db) : IClassFixture<GcDb>, IAsyncLifetime
{
    /// <summary>
    /// The tests of this class share one database and one job kind. A job an earlier test left behind (the stuck-handler tests leave one running, which
    /// comes back when its lease runs out) would run in a later test's pollers and be counted there, so each test starts with none.
    /// </summary>
    public async ValueTask InitializeAsync()
    {
        if (Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost)
            return;

        await using var cmd = db.DataSource.CreateCommand("DELETE FROM job WHERE kind = 'load.job'");
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const double _memoryBoundMib = 128;

    /// <summary>Counts executions per payload id and optionally takes a while.</summary>
    private sealed class CountingHandler(TimeSpan work, Func<long, CancellationToken, Task>? extra = null) : IJobHandler
    {
        public ConcurrentDictionary<long, int> Runs { get; } = new();

        public string Kind => "load.job";

        public async Task HandleAsync(JobRecord job, CancellationToken ct)
        {
            using var payload = System.Text.Json.JsonDocument.Parse(job.PayloadJson);
            var id = payload.RootElement.GetProperty("n").GetInt64();
            Runs.AddOrUpdate(id, 1, (_, n) => n + 1);
            if (work > TimeSpan.Zero)
                await Task.Delay(work, ct);
            if (extra is not null)
                await extra(id, ct);
        }
    }

    private static JobPollerOptions Fast(TimeSpan? lease = null) => new()
    {
        PollInterval = TimeSpan.FromMilliseconds(20),
        LeaseDuration = lease ?? TimeSpan.FromSeconds(30),
        BatchSize = 10,
        MaxAttempts = 5,
        RetryBaseDelay = TimeSpan.Zero,
        RetryMaxDelay = TimeSpan.FromSeconds(1),
    };

    private static long _nextPayload;

    private static async Task<List<long>> EnqueueAsync(PostgresJobStore store, int count)
    {
        var ids = new List<long>(count);
        for (var i = 0; i < count; i++)
        {
            var n = Interlocked.Increment(ref _nextPayload);
            var id = await store.EnqueueAsync("load.job", $"{{\"n\":{n}}}", dedupeKey: $"{Guid.NewGuid():N}", ct: Ct);
            ids.Add(id!.Value);
        }

        return ids;
    }

    private async Task<Dictionary<string, long>> StatesAsync(IEnumerable<long> ids)
    {
        await using var cmd = db.DataSource.CreateCommand("SELECT state, count(*) FROM job WHERE id = ANY($1) GROUP BY state");
        cmd.Parameters.Add(new NpgsqlParameter { Value = ids.ToArray() });
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        var counts = new Dictionary<string, long>();
        while (await reader.ReadAsync(Ct))
            counts[reader.GetString(0)] = reader.GetInt64(1);
        return counts;
    }

    private static async Task StopAsync(CancellationTokenSource stop, IEnumerable<Task> runs)
    {
        await stop.CancelAsync();
        await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_ten_times_backlog_drains_across_pollers_with_every_job_run_exactly_once()
    {
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var handler = new CountingHandler(TimeSpan.FromMilliseconds(10));
        var backlog = LoadProfile.Tenfold(LoadProfile.IntendedJobsPerHour / 2); // half an hour of work at 10x, all due at once
        var ids = await EnqueueAsync(store, backlog);
        var memory = MemoryWatch.Start();
        using var stop = new CancellationTokenSource();
        var pollers = Enumerable.Range(0, 4).Select(_ => new JobPoller(store, [handler], TimeProvider.System, Fast())).ToArray();
        var clock = Stopwatch.StartNew();
        var runs = pollers.Select(p => Task.Run(() => p.RunAsync(stop.Token), Ct)).ToArray();

        var drained = await Probe.UntilAsync(() => handler.Runs.Count == backlog && handler.Runs.Values.Sum() >= backlog, TimeSpan.FromSeconds(90), Ct);
        var elapsed = clock.Elapsed;
        var settled = await Probe.UntilAsync(() => StatesAsync(ids).GetAwaiter().GetResult().GetValueOrDefault("succeeded") == backlog, TimeSpan.FromSeconds(30), Ct);
        await StopAsync(stop, runs);

        TestContext.Current.SendDiagnosticMessage($"{backlog} jobs x 10 ms drained by 4 pollers in {elapsed.TotalSeconds:F1} s ({backlog / elapsed.TotalSeconds:F0} jobs/s)");
        Assert.True(drained, $"only {handler.Runs.Count} of {backlog} jobs ran");
        Assert.True(settled, "not every job reached succeeded");
        Assert.All(handler.Runs, run => Assert.Equal(1, run.Value));
        Assert.All(pollers, p => Assert.Null(p.LastPollError));
        // 10x the intended hourly rate must clear the half-hour backlog in well under a minute.
        Assert.True(elapsed < TimeSpan.FromSeconds(60), $"drain took {elapsed.TotalSeconds:F1} s");
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB");
    }

    [Fact]
    public async Task A_handler_that_runs_for_several_leases_is_not_run_a_second_time()
    {
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var handler = new CountingHandler(TimeSpan.FromSeconds(2.5));
        var ids = await EnqueueAsync(store, 3);
        using var stop = new CancellationTokenSource();
        // Lease of 600 ms: the handler needs four of them, so the renewals alone keep the other pollers away.
        var pollers = Enumerable.Range(0, 3).Select(_ => new JobPoller(store, [handler], TimeProvider.System, Fast(TimeSpan.FromMilliseconds(600)))).ToArray();
        var runs = pollers.Select(p => Task.Run(() => p.RunAsync(stop.Token), Ct)).ToArray();

        var settled = await Probe.UntilAsync(() => StatesAsync(ids).GetAwaiter().GetResult().GetValueOrDefault("succeeded") == 3, TimeSpan.FromSeconds(30), Ct);
        await StopAsync(stop, runs);

        Assert.True(settled, "the slow jobs never finished");
        Assert.All(handler.Runs, run => Assert.Equal(1, run.Value));
    }

    [Fact]
    public async Task A_handler_that_never_returns_holds_one_poller_but_not_the_queue_and_shutdown_is_prompt()
    {
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var stuckOnce = 0;
        var handler = new CountingHandler(TimeSpan.Zero, async (_, ct) =>
        {
            if (Interlocked.Exchange(ref stuckOnce, 1) == 0)
                await Task.Delay(Timeout.Infinite, ct);
        });
        var ids = await EnqueueAsync(store, 60);
        using var stop = new CancellationTokenSource();
        var pollers = Enumerable.Range(0, 4).Select(_ => new JobPoller(store, [handler], TimeProvider.System, Fast(TimeSpan.FromSeconds(5)))).ToArray();
        var runs = pollers.Select(p => Task.Run(() => p.RunAsync(stop.Token), Ct)).ToArray();

        var drained = await Probe.UntilAsync(() => StatesAsync(ids).GetAwaiter().GetResult().GetValueOrDefault("succeeded") == ids.Count - 1, TimeSpan.FromSeconds(30), Ct);
        var shutdown = Stopwatch.StartNew();
        await StopAsync(stop, runs);

        Assert.True(drained, "the three free pollers did not drain the rest of the queue");
        Assert.True(shutdown.Elapsed < TimeSpan.FromSeconds(5), $"shutdown took {shutdown.ElapsedMilliseconds} ms with a stuck handler");
    }

    [Fact]
    public async Task A_handler_that_ignores_cancellation_times_out_and_does_not_stall_the_only_poller()
    {
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var hung = new TaskCompletionSource();
        var stuckOnce = 0;
        var handler = new CountingHandler(TimeSpan.Zero, async (_, _) =>
        {
            if (Interlocked.Exchange(ref stuckOnce, 1) == 0)
                await hung.Task; // deliberately ignores the token
        });
        var ids = await EnqueueAsync(store, 20);
        using var stop = new CancellationTokenSource();
        var poller = new JobPoller(store, [handler], TimeProvider.System, Fast() with { DefaultHandlerTimeout = TimeSpan.FromMilliseconds(300) });
        var run = Task.Run(() => poller.RunAsync(stop.Token), Ct);

        var drained = await Probe.UntilAsync(() => StatesAsync(ids).GetAwaiter().GetResult().GetValueOrDefault("succeeded") == ids.Count, TimeSpan.FromSeconds(30), Ct);
        var degraded = poller.ReadHealth().HungHandlers;
        hung.SetResult();
        await StopAsync(stop, [run]);

        Assert.True(drained, "one hung handler stalled the single poller");
        Assert.Equal(1, degraded);
    }

    [Fact]
    public async Task Killing_every_database_connection_while_pollers_run_loses_no_job()
    {
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var handler = new CountingHandler(TimeSpan.FromMilliseconds(15));
        var count = 200;
        var ids = await EnqueueAsync(store, count);
        using var stop = new CancellationTokenSource();
        // A 2 s lease: a job whose completion write was killed comes back after the lease expires, so the run still ends clean.
        var pollers = Enumerable.Range(0, 4).Select(_ => new JobPoller(store, [handler], TimeProvider.System, Fast(TimeSpan.FromSeconds(2)) with { MaxAttempts = 20 })).ToArray();
        var runs = pollers.Select(p => Task.Run(() => p.RunAsync(stop.Token), Ct)).ToArray();
        var kills = 0;

        await using var killerSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.ConnectionString) { Pooling = false }.ConnectionString);
        await using var killer = await killerSource.OpenConnectionAsync(Ct);
        var chaos = Stopwatch.StartNew();
        while (chaos.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(200, Ct);
            await using var cmd = new NpgsqlCommand("SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()", killer);
            kills += Convert.ToInt32(await cmd.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
        }

        var settled = await Probe.UntilAsync(() => SafeStates(ids).GetValueOrDefault("succeeded") == count, TimeSpan.FromSeconds(60), Ct);
        await StopAsync(stop, runs);

        TestContext.Current.SendDiagnosticMessage($"{kills} backends killed; {handler.Runs.Values.Sum() - count} extra executions after lost completions");
        Assert.True(kills > 0, "the chaos loop never killed a connection, so nothing was proven");
        Assert.True(settled, $"states after chaos: {string.Join(", ", SafeStates(ids).Select(s => $"{s.Key}={s.Value}"))}");
        Assert.Equal(count, handler.Runs.Count);
        Assert.Equal(0L, SafeStates(ids).GetValueOrDefault("failed"));
    }

    private Dictionary<string, long> SafeStates(IEnumerable<long> ids)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                return StatesAsync(ids).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is NpgsqlException or System.IO.IOException)
            {
                Thread.Sleep(50);
            }
        }

        return [];
    }

    [Fact]
    [Trait("Category", "Soak")]
    public async Task Soak_a_steady_ten_times_job_rate_leaves_no_job_behind_and_memory_flat()
    {
        LoadProfile.RequireSoak();
        GcTestSkip.WithoutDatabase();
        var store = new PostgresJobStore(db.DataSource);
        var handler = new CountingHandler(TimeSpan.FromMilliseconds(5));
        using var stop = new CancellationTokenSource();
        var pollers = Enumerable.Range(0, 2).Select(_ => new JobPoller(store, [handler], TimeProvider.System, Fast())).ToArray();
        var runs = pollers.Select(p => Task.Run(() => p.RunAsync(stop.Token), Ct)).ToArray();
        var memory = MemoryWatch.Start();
        var perSecond = Math.Max(1, LoadProfile.Tenfold(LoadProfile.IntendedJobsPerHour) / 3600 + 1);
        var all = new List<long>();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(LoadProfile.SoakSeconds))
        {
            all.AddRange(await EnqueueAsync(store, perSecond));
            await Task.Delay(1000, Ct);
        }

        var settled = await Probe.UntilAsync(() => SafeStates(all).GetValueOrDefault("succeeded") == all.Count, TimeSpan.FromSeconds(60), Ct);
        await StopAsync(stop, runs);

        Assert.True(settled, "jobs were left behind");
        Assert.All(handler.Runs, run => Assert.Equal(1, run.Value));
        Assert.True(memory.GrowthMib() < _memoryBoundMib, $"managed memory grew {memory.GrowthMib():F1} MiB over {LoadProfile.SoakSeconds}s");
    }
}
