using System.Collections.Concurrent;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GcDigest;

/// <summary>
/// The digest wake producer (doc 06 "Wake model" and WP2, C08). It reads the GC notify stream, and for each new message plans the
/// inbox rows with <see cref="GcDigestPlanner"/> and writes them through <see cref="IInboxStore"/> (Agents.Abstractions). It
/// holds no state a restart must keep: a GC's first notification after start sets its cursor to just before that message, so
/// history from before the process started is not re-enqueued, and a row's dedupe key makes a repeat a no-op. Messages written
/// while the server was down are not digested; they stay in the log and in the backread of the agent's next turn.
/// </summary>
public sealed partial class GcDigestProducer(
    IGcNotificationSource notifications,
    IGcAgentContextReader stream,
    IGcMembershipSource memberships,
    IInboxStore inbox,
    IDigestCadence cadence,
    GcDigestOptions options,
    TimeProvider time,
    ILogger<GcDigestProducer> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, long> _cursors = new();

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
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
                        _cursors.TryAdd(notification.GcId, Math.Max(0, notification.Seq - 1));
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

    /// <summary>Plans and writes the rows for every message of <paramref name="gcId"/> past the cursor, up to <paramref name="throughSeq"/>.</summary>
    public async Task ProcessAsync(Guid gcId, long throughSeq, CancellationToken ct)
    {
        var cursor = _cursors.GetOrAdd(gcId, static (_, through) => Math.Max(0, through - 1), throughSeq);
        if (cursor >= throughSeq)
            return;

        var snapshot = await memberships.LoadAsync(gcId, ct).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var digestAt = cadence.NextDigestAt(now);
        var messages = await stream.ReadAsync(gcId, cursor, 0, 0, options.BatchSize, ct).ConfigureAwait(false);

        var highest = cursor;
        foreach (var message in messages.Where(m => m.N > cursor && m.N <= throughSeq).OrderBy(m => m.N))
        {
            if (snapshot is not null)
            {
                foreach (var row in GcDigestPlanner.Plan(snapshot, message, now, digestAt))
                    await inbox.EnqueueAsync(row, ct).ConfigureAwait(false);
            }

            highest = Math.Max(highest, message.N);
        }

        _cursors[gcId] = highest;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Digest producer: a pass over GC {GcId} failed. The next notification for the GC tries again.")]
    private partial void LogPassFailed(Guid gcId, Exception ex);
}
