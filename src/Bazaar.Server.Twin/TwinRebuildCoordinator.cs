using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Twin;

/// <summary>Timing of the Twin rebuild trigger (doc 25: Kanban edits debounced 10 minutes, weekly full rebuild).</summary>
/// <param name="KanbanDebounce">Quiet time after the last Kanban edit before the rebuild runs.</param>
/// <param name="FullRebuildInterval">How often every known project is rebuilt regardless of events.</param>
public sealed record TwinRebuildOptions(TimeSpan KanbanDebounce, TimeSpan FullRebuildInterval)
{
    /// <summary>The documented defaults: 10 minutes and 7 days.</summary>
    public TwinRebuildOptions()
        : this(TimeSpan.FromMinutes(10), TimeSpan.FromDays(7))
    {
    }
}

/// <summary>
/// The event-driven rebuild trigger. <see cref="NotifyAsync"/> marks the project stale and queues a rebuild: at once for a merge, tag,
/// CI or Vault change, after the debounce for Kanban edits (each new edit restarts the wait unless an urgent change is already queued).
/// <see cref="RunDueAsync"/> runs what is due and the weekly full rebuild; the hosted service calls it on a short tick. Time comes from
/// the injected <see cref="TimeProvider"/>, so tests need no waiting. A rebuild that throws is logged and queued again for the next tick.
/// </summary>
public sealed class TwinRebuildCoordinator(
    ITwinFactStore store,
    ITwinBuilder builder,
    TwinRebuildOptions options,
    TimeProvider time,
    Microsoft.Extensions.Logging.ILogger<TwinRebuildCoordinator>? logger = null) : ITwinChangeSignal
{
    private static readonly Action<ILogger, string, Exception?> _rebuildFailed =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(2, "TwinRebuildFailed"), "Twin rebuild of {Project} failed; it is queued again.");

    private readonly object _gate = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private DateTimeOffset? _lastFull;

    /// <inheritdoc />
    public async Task NotifyAsync(string projectId, TwinChangeKind kind, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        await store.MarkProjectStaleAsync(projectId, ct).ConfigureAwait(false);

        var now = time.GetUtcNow();
        lock (_gate)
        {
            _pending.TryGetValue(projectId, out var current);
            _pending[projectId] = kind == TwinChangeKind.KanbanEdited
                ? new Pending(current?.Urgent ?? false, now + options.KanbanDebounce)
                : new Pending(true, now);
        }
    }

    /// <summary>The projects waiting for a rebuild, for diagnostics and tests.</summary>
    public IReadOnlyCollection<string> PendingProjects
    {
        get
        {
            lock (_gate)
            {
                return _pending.Keys.Order(StringComparer.Ordinal).ToArray();
            }
        }
    }

    /// <summary>Rebuilds every project whose change is due, and every known project when the full-rebuild interval has passed.</summary>
    /// <returns>The projects rebuilt, in ordinal order.</returns>
    public async Task<IReadOnlyList<string>> RunDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = new SortedSet<string>(StringComparer.Ordinal);

        if (_lastFull is null)
        {
            _lastFull = now;
        }
        else if (now - _lastFull >= options.FullRebuildInterval)
        {
            _lastFull = now;
            foreach (var project in await store.ListProjectsAsync(ct).ConfigureAwait(false))
            {
                due.Add(project);
            }
        }

        lock (_gate)
        {
            foreach (var (project, pending) in _pending)
            {
                if (pending.Urgent || pending.DueAt <= now)
                {
                    due.Add(project);
                }
            }

            foreach (var project in due)
            {
                _pending.Remove(project);
            }
        }

        var done = new List<string>();
        foreach (var project in due)
        {
            try
            {
                await builder.RebuildAsync(project, ct).ConfigureAwait(false);
                done.Add(project);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    _rebuildFailed(logger, project, ex);
                }
                lock (_gate)
                {
                    _pending[project] = new Pending(true, now);
                }
            }
        }

        return done;
    }

    private sealed record Pending(bool Urgent, DateTimeOffset DueAt);
}

/// <summary>Drives <see cref="TwinRebuildCoordinator.RunDueAsync"/> on a short tick for the life of the host.</summary>
public sealed class TwinRebuildService(TwinRebuildCoordinator coordinator, TimeSpan? tick = null) : Microsoft.Extensions.Hosting.BackgroundService
{
    private readonly TimeSpan _tick = tick ?? TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_tick);
        try
        {
            do
            {
                await coordinator.RunDueAsync(stoppingToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Host stop.
        }
    }
}
