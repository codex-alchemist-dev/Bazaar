using System.Collections.Concurrent;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Consumers;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GcDigest;

/// <summary>
/// The digest wake producer (doc 06 "Wake model" and WP2, C08; doc 13 "Restart"). It reads the GC notify stream, and for each new
/// message plans the inbox rows with <see cref="GcDigestPlanner"/> and writes them through <see cref="IInboxStore"/>
/// (Agents.Abstractions). Its position per GC is kept in <c>consumer_cursor</c> through <see cref="IConsumerCursorStore"/> under
/// the consumer name <see cref="ConsumerName"/>, so a restart resumes where the last run stopped: on start every GC with a stored
/// cursor is read up to its head, and a GC with no cursor (new, or from before this consumer existed) is read from the start but
/// only for messages younger than <see cref="GcDigestOptions.CatchUpWindowHours"/>. A row's dedupe key makes a repeat a no-op, so
/// the cursor may safely lag. Without a cursor store the producer degrades to the old in-memory cursors: history from before the
/// process started is then not re-enqueued.
/// </summary>
public sealed partial class GcDigestProducer(
    IGcNotificationSource notifications,
    IGcAgentContextReader stream,
    IGcMembershipSource memberships,
    IInboxStore inbox,
    IDigestCadence cadence,
    GcDigestOptions options,
    TimeProvider time,
    ILogger<GcDigestProducer> logger,
    IConsumerCursorStore? cursorStore = null) : BackgroundService
{
    /// <summary>The consumer name this producer stores its cursors under.</summary>
    public const string ConsumerName = "gc-digest";

    private readonly ConcurrentDictionary<Guid, long> _cursors = new();

    // A GC's pass is serial: the startup catch-up and the notification loop share one gate so they never interleave.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await CatchUpAsync(stoppingToken).ConfigureAwait(false);

            await foreach (var notification in notifications.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    if (notification.Reconnected)
                    {
                        // Whatever committed while the connection was down: every GC seen so far is read up to its head.
                        foreach (var gcId in _cursors.Keys)
                            await ProcessAsync(gcId, long.MaxValue, stoppingToken).ConfigureAwait(false);
                    }
                    else if (notification.GcId != Guid.Empty)
                    {
                        await ProcessAsync(notification.GcId, notification.Seq, stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogPassFailed(notification.GcId, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Reads every GC that has a stored cursor up to its head: the messages written while the server was down (doc 13 "Restart").
    /// A failure on one GC is logged and the others still run; the GC's next notification tries again.
    /// </summary>
    public async Task CatchUpAsync(CancellationToken ct)
    {
        if (cursorStore is null)
            return;

        IReadOnlyList<Guid> known;
        try
        {
            known = await cursorStore.ListGcIdsAsync(ConsumerName, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPassFailed(Guid.Empty, ex);
            return;
        }

        foreach (var gcId in known)
        {
            try
            {
                await ProcessAsync(gcId, long.MaxValue, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPassFailed(gcId, ex);
            }
        }
    }

    /// <summary>Plans and writes the rows for every message of <paramref name="gcId"/> past the cursor, up to <paramref name="throughSeq"/>.</summary>
    public async Task ProcessAsync(Guid gcId, long throughSeq, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ProcessLockedAsync(gcId, throughSeq, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ProcessLockedAsync(Guid gcId, long throughSeq, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        long cursor;
        DateTimeOffset oldestWanted = DateTimeOffset.MinValue;
        if (!_cursors.TryGetValue(gcId, out cursor))
        {
            if (cursorStore is null)
            {
                // No store: history from before this process started is not re-enqueued.
                cursor = Math.Max(0, throughSeq - 1);
            }
            else
            {
                cursor = await cursorStore.GetAsync(ConsumerName, gcId, ct).ConfigureAwait(false);
                if (cursor == 0)
                    oldestWanted = now - TimeSpan.FromHours(options.CatchUpWindowHours);
            }
        }

        if (cursor >= throughSeq)
        {
            _cursors[gcId] = cursor;
            return;
        }

        var snapshot = await memberships.LoadAsync(gcId, ct).ConfigureAwait(false);
        var digestAt = cadence.NextDigestAt(now);

        // Page by the version counter (Ev): the reader orders by it, and editAfter = long.MaxValue keeps edits of old messages out.
        var highest = cursor;
        long afterEv = 0;
        while (true)
        {
            var page = await stream.ReadAsync(gcId, cursor, long.MaxValue, afterEv, options.BatchSize, ct).ConfigureAwait(false);
            if (page.Count == 0)
                break;

            foreach (var message in page.Where(m => m.N > cursor && m.N <= throughSeq).OrderBy(m => m.N))
            {
                if (snapshot is not null && message.Ts >= oldestWanted)
                {
                    foreach (var row in GcDigestPlanner.Plan(snapshot, message, now, digestAt))
                        await inbox.EnqueueAsync(row, ct).ConfigureAwait(false);
                }

                highest = Math.Max(highest, message.N);
            }

            var lastEv = page.Max(m => m.Ev);
            if (page.Count < options.BatchSize || lastEv <= afterEv)
                break;
            afterEv = lastEv;
        }

        // Stored only after every row of the pass is written: a failure above leaves the old cursor, and the dedupe key absorbs the repeat.
        if (highest > cursor && cursorStore is not null)
            await cursorStore.AdvanceAsync(ConsumerName, gcId, highest, ct).ConfigureAwait(false);

        _cursors[gcId] = highest;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Digest producer: a pass over GC {GcId} failed. The next notification for the GC tries again.")]
    private partial void LogPassFailed(Guid gcId, Exception ex);
}
