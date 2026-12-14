using System.Text.Json;
using System.Threading.Channels;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Gc.Read;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// Feeds the event bridge from the two NOTIFY channels that carry events in the repo today (doc 38, WP-R6). Two sources:
/// <list type="bullet">
/// <item><description>GC events (<c>gc</c>): an <see cref="IGcWakeSource"/> subscription. Each hint is the newest seq of a GC,
/// so the listener reads that GC's <c>gc_event</c> rows from its cursor to the hint. Council decisions and new messages both
/// arrive here.</description></item>
/// <item><description>Task events (<c>kanban_event</c>, doc 12): this class holds its own <c>LISTEN</c> connection, because
/// the GC wake source listens only to <c>gc</c>. Each hint names one task event seq, which is read by seq.</description></item>
/// </list>
/// Notifications are queued and drained by one worker, so the bridge never runs on the notification thread.
/// </summary>
/// <remarks>
/// Known gaps (see the WP-R6 report): the GC cursor for a GC is set on first sight to its newest seq, so events before the
/// process started are not replayed. A kanban hint sent while the connection is down is not replayed. PR and Vault sources
/// have no channel yet, so nothing feeds them.
/// </remarks>
public sealed partial class RyuseiEventListener : IHostedService, IAsyncDisposable
{
    /// <summary>How long a GC subscription waits before it loops again, so cancellation is noticed without a wake.</summary>
    private static readonly TimeSpan _gcWaitTimeout = TimeSpan.FromSeconds(30);

    private readonly IRyuseiEventSource _source;
    private readonly RyuseiEventBridge _bridge;
    private readonly IGcWakeSource _gc;
    private readonly GcListenerOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RyuseiEventListener> _logger;
    private readonly Func<double> _jitter;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<long> _taskEventSeqs = Channel.CreateUnbounded<long>(new UnboundedChannelOptions { SingleReader = true });

    // Only the GC follower task reads and writes this, so it needs no lock.
    private readonly Dictionary<Guid, long> _gcCursors = [];
    private Task? _kanbanListen;
    private Task? _kanbanWorker;
    private Task? _gcFollower;

    public RyuseiEventListener(
        IRyuseiEventSource source,
        RyuseiEventBridge bridge,
        IGcWakeSource gc,
        GcListenerOptions? options = null,
        TimeProvider? timeProvider = null,
        ILogger<RyuseiEventListener>? logger = null,
        Func<double>? jitter = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(gc);
        _source = source;
        _bridge = bridge;
        _gc = gc;
        _options = options ?? GcListenerOptions.Default;
        _time = timeProvider ?? TimeProvider.System;
        _jitter = jitter ?? Random.Shared.NextDouble;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<RyuseiEventListener>.Instance;
    }

    /// <summary>Parses a <c>kanban_event</c> payload (<c>{"task_id","seq","kind"}</c>) and returns its seq.</summary>
    public static bool TryParseTaskEventSeq(string payload, out long seq)
    {
        seq = 0;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            // TryGetInt64 throws on a value that is not a number, so the kind is checked first. A bad payload is dropped, never thrown.
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("seq", out var s)
                && s.ValueKind == JsonValueKind.Number
                && s.TryGetInt64(out seq);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Starts the three background loops. Idempotent.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _gcFollower ??= Task.Run(() => FollowGcAsync(_stop.Token), CancellationToken.None);
            _kanbanWorker ??= Task.Run(() => DrainTaskEventsAsync(_stop.Token), CancellationToken.None);
            _kanbanListen ??= Task.Run(() => ListenTaskEventsAsync(_stop.Token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] running;
        lock (_gate)
        {
            running = new[] { _gcFollower, _kanbanWorker, _kanbanListen }.OfType<Task>().ToArray();
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(running).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>The wait before a retry: the configured minimum plus up to half of it, so listeners that lost the same connection do not retry together.</summary>
    private TimeSpan ReconnectDelay() => _options.ReconnectMin + (_options.ReconnectMin * (0.5 * _jitter()));

    private async Task FollowGcAsync(CancellationToken ct)
    {
        using var subscription = _gc.Subscribe();
        while (!ct.IsCancellationRequested)
        {
            GcWake? wake;
            try
            {
                wake = await subscription.WaitAsync(_gcWaitTimeout, _time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // A wait that fails is logged and backed off, so the follower keeps running and never spins.
                LogWaitFailed(_logger, ex);
                try
                {
                    await Task.Delay(ReconnectDelay(), _time, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            if (wake is null)
            {
                continue;
            }

            var heads = new Dictionary<Guid, long>(wake.Heads);
            if (wake.Resync)
            {
                // The listener reconnected, so hints may have been missed. Each GC this follower has seen is checked against its head.
                try
                {
                    foreach (var (gcId, head) in await _source.ReadGcHeadsAsync(_gcCursors.Keys.ToArray(), ct).ConfigureAwait(false))
                    {
                        heads[gcId] = Math.Max(heads.GetValueOrDefault(gcId), head);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // The hints already in this wake still run. The next resync or hint checks these GCs again.
                    LogResyncFailed(_logger, ex);
                }
            }

            foreach (var (gcId, head) in heads)
            {
                try
                {
                    await ProcessGcAsync(gcId, head, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // The cursor stops at the last row that was handled, so the next hint for this GC resumes at the row that failed.
                    // A row that was not handled is retried; the rows before it are not replayed.
                    LogGcFailed(_logger, gcId, ex);
                }
            }
        }
    }

    private async Task ProcessGcAsync(Guid gcId, long head, CancellationToken ct)
    {
        // A GC seen for the first time starts at its hinted head, so history before this process is not replayed.
        var from = _gcCursors.TryGetValue(gcId, out var cursor) ? cursor : head - 1;
        if (head <= from)
        {
            return;
        }

        foreach (var row in await _source.ReadGcEventsAsync(gcId, from, head, ct).ConfigureAwait(false))
        {
            var envelope = RyuseiEventMapping.FromGcEvent(row.Kind, gcId, row.AuthorKind, row.AuthorId, row.Seq);
            if (envelope is not null)
            {
                await _bridge.HandleAsync(envelope, _time.GetUtcNow(), ct).ConfigureAwait(false);
            }

            // The cursor moves row by row, so a row that fails is retried alone and the rows before it are not replayed.
            _gcCursors[gcId] = row.Seq;
        }

        _gcCursors[gcId] = head;
    }

    private Task ListenTaskEventsAsync(CancellationToken ct) =>
        _source.ListenAsync(
            TaskEventKinds.NotifyChannel,
            payload =>
            {
                if (TryParseTaskEventSeq(payload, out var seq))
                {
                    _taskEventSeqs.Writer.TryWrite(seq);
                }
                else
                {
                    LogBadPayload(_logger);
                }
            },
            (delay, ex) => LogListenLost(_logger, delay, ex),
            _options,
            _time,
            ct);

    private async Task DrainTaskEventsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var seq in _taskEventSeqs.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await ProcessTaskEventAsync(seq, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // One bad event is logged and dropped; the worker keeps draining the rest.
                    LogTaskEventFailed(_logger, seq, ex);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task ProcessTaskEventAsync(long seq, CancellationToken ct)
    {
        if (await _source.ReadTaskEventAsync(seq, ct).ConfigureAwait(false) is not { } row)
        {
            return;
        }

        var envelope = RyuseiEventMapping.FromTaskEvent(row.Kind, row.ProjectId, row.TaskId, row.Payload);
        if (envelope is not null)
        {
            await _bridge.HandleAsync(envelope, _time.GetUtcNow(), ct).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event listener connection lost; reconnecting (next wait {Delay}).")]
    private static partial void LogListenLost(ILogger logger, TimeSpan delay, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignored a kanban event notification with an unreadable payload.")]
    private static partial void LogBadPayload(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event bridge could not read GC {GcId}; it retries on the next hint.")]
    private static partial void LogGcFailed(ILogger logger, Guid gcId, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event bridge could not process task event seq {Seq}.")]
    private static partial void LogTaskEventFailed(ILogger logger, long seq, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event bridge could not read GC heads after a reconnect; the next hint checks them.")]
    private static partial void LogResyncFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event bridge GC wait failed; it backs off and waits again.")]
    private static partial void LogWaitFailed(ILogger logger, Exception ex);
}
