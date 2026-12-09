namespace Bazaar.Client.OfflineSync;

/// <summary>
/// Operator settings for replay scheduling (doc 56 section 6; PROPOSED, owner pending). Safe shipped defaults; the floors cannot be
/// loosened below, so a bad value cannot make a client hammer the server.
/// </summary>
public sealed record OfflineReplayOptions
{
    /// <summary>The shortest allowed <see cref="Interval"/>.</summary>
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(30);

    /// <summary>Whether the client replays on its own. Default true; false leaves replay to explicit <see cref="OfflineSyncClient.SyncAsync"/> calls.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>How long to wait after a run that ended well (queue drained) before the next one. Default 5 minutes; floor 30 seconds.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The longest wait while the server is unreachable, stalled or missing a module. Default 15 minutes; never below <see cref="Interval"/>.</summary>
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>The first wait after a failed run. Default 30 seconds, doubling up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Each wait is stretched or shrunk by up to this fraction at random, so a fleet of clients does not move in step. Default 0.2; clamped to 0 to 0.5.</summary>
    public double Jitter { get; init; } = 0.2;

    /// <summary>The options with the floors applied.</summary>
    public OfflineReplayOptions Normalized()
    {
        var interval = Interval < MinimumInterval ? MinimumInterval : Interval;
        var initial = InitialBackoff < MinimumInterval ? MinimumInterval : InitialBackoff;
        var max = MaxBackoff < interval ? interval : MaxBackoff;
        return this with { Interval = interval, InitialBackoff = initial, MaxBackoff = max, Jitter = Math.Clamp(double.IsNaN(Jitter) ? 0.2 : Jitter, 0, 0.5) };
    }

    /// <summary>Reads the options from a setting lookup (environment variables on the shipped heads). Unreadable values keep the default.</summary>
    /// <param name="get">Returns a setting's text, or null.</param>
    public static OfflineReplayOptions FromSettings(Func<string, string?> get)
    {
        ArgumentNullException.ThrowIfNull(get);
        var options = new OfflineReplayOptions();
        if (get("BAZAAR_OFFLINE_REPLAY") is { } enabled && bool.TryParse(enabled, out var on))
        {
            options = options with { Enabled = on };
        }

        options = options with
        {
            Interval = Seconds(get("BAZAAR_OFFLINE_REPLAY_INTERVAL_SECONDS"), options.Interval),
            MaxBackoff = Seconds(get("BAZAAR_OFFLINE_REPLAY_MAX_BACKOFF_SECONDS"), options.MaxBackoff),
        };
        return options.Normalized();
    }

    private static TimeSpan Seconds(string? text, TimeSpan fallback) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 && s < 86400
            ? TimeSpan.FromSeconds(s)
            : fallback;
}

/// <summary>
/// Replays the offline queue on a schedule (doc 56 section 6; PROPOSED, owner pending). It runs once at start, then waits
/// <see cref="OfflineReplayOptions.Interval"/> after a drained run, or backs off exponentially (from
/// <see cref="OfflineReplayOptions.InitialBackoff"/> to <see cref="OfflineReplayOptions.MaxBackoff"/>) after an offline, stalled or
/// waiting-for-module run. Every wait is jittered. <see cref="Poke"/> cuts a wait short and resets the backoff: call it on reconnect and
/// after a write is queued.
/// </summary>
public sealed class OfflineReplayScheduler : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<OfflineReplayResult>> _run;
    private readonly OfflineReplayOptions _options;
    private readonly Func<double> _random;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _poke = new(0, 1);
    private Task? _loop;

    /// <summary>Creates the scheduler.</summary>
    /// <param name="run">One replay run, normally <see cref="OfflineSyncClient.SyncAsync"/>.</param>
    /// <param name="options">The settings.</param>
    /// <param name="log">Writes one diagnostic line.</param>
    /// <param name="random">Returns a number in [0, 1); injectable for tests.</param>
    /// <param name="delay">Waits; injectable for tests.</param>
    public OfflineReplayScheduler(
        Func<CancellationToken, Task<OfflineReplayResult>> run,
        OfflineReplayOptions? options = null,
        Action<string>? log = null,
        Func<double>? random = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        _run = run;
        _options = (options ?? new OfflineReplayOptions()).Normalized();
        _log = log ?? (static _ => { });
        _random = random ?? Random.Shared.NextDouble;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The wait before the next run after <paramref name="status"/>, given how many failed runs came before (0 for the first).</summary>
    /// <param name="status">How the last run ended.</param>
    /// <param name="failures">Consecutive failed runs before this one.</param>
    /// <returns>The jittered wait.</returns>
    public TimeSpan NextWait(OfflineReplayStatus status, int failures)
    {
        var baseWait = status == OfflineReplayStatus.Drained
            ? _options.Interval
            : TimeSpan.FromTicks(Math.Min(_options.MaxBackoff.Ticks, (long)(_options.InitialBackoff.Ticks * Math.Pow(2, Math.Min(failures, 30)))));
        var factor = 1 + ((_random() * 2) - 1) * _options.Jitter;
        return TimeSpan.FromTicks((long)(baseWait.Ticks * factor));
    }

    /// <summary>Starts the loop. Does nothing when replay is disabled or the loop already runs.</summary>
    public void Start()
    {
        if (!_options.Enabled || _loop is not null)
        {
            return;
        }

        _loop = Task.Run(() => LoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <summary>Runs the next replay now instead of waiting, and resets the backoff. Safe to call at any time and from any thread.</summary>
    public void Poke()
    {
        try
        {
            _poke.Release();
        }
        catch (SemaphoreFullException)
        {
            // A poke is already waiting.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping is the point.
            }
        }

        _stop.Dispose();
        _poke.Dispose();
    }

    private async Task LoopAsync(CancellationToken token)
    {
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            OfflineReplayStatus status;
            try
            {
                status = (await _run(token).ConfigureAwait(false)).Status;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidOperationException ex)
            {
                // A run was already in progress (a person triggered one); try again after the normal wait.
                _log($"Bazaar: offline replay skipped: {ex.Message}");
                status = OfflineReplayStatus.Drained;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log($"Bazaar: offline replay failed: {ex.Message}");
                status = OfflineReplayStatus.Stalled;
            }

            var wait = NextWait(status, failures);
            failures = status == OfflineReplayStatus.Drained ? 0 : failures + 1;
            if (!await WaitAsync(wait, token).ConfigureAwait(false))
            {
                failures = 0;
            }
        }
    }

    /// <summary>Waits for the delay or a poke. Returns true when the full wait elapsed, false when a poke cut it short.</summary>
    private async Task<bool> WaitAsync(TimeSpan wait, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timer = _delay(wait, linked.Token);
        var poked = _poke.WaitAsync(linked.Token);
        try
        {
            var first = await Task.WhenAny(timer, poked).ConfigureAwait(false);
            var elapsed = first == timer;
            await linked.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(Settle(timer), Settle(poked)).ConfigureAwait(false);
            return elapsed;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    private static async Task Settle(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The loser of the race is cancelled on purpose.
        }
    }
}
