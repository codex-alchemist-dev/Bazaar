using System.Threading.Channels;
using Bazaar.Server.Skimmer.Labels;
using Bazaar.Server.Skimmer.Promotion;
using Bazaar.Server.Skimmer.Shadow;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Bazaar.Server.Gc.Skimmer.Postgres;

/// <summary>
/// Hosts the shadow consumers on GC notifications (doc 13, "Placement"): a commit's NOTIFY queues its GC, and one worker runs
/// the per-agent <see cref="ShadowConsumer"/> for every agent that is an active member of that GC. Bursts coalesce, because the
/// consumer reads from its cursor and decides everything pending. After a listener reconnect, any notification may have been
/// missed, so every GC an agent belongs to is queued once. A failure is logged and the GC is picked up by the next
/// notification, since the cursor is the highest recorded seq. It never wakes or enqueues anything.
/// <para>
/// The queue is bounded (<see cref="GcShadowConsumerOptions.MaxPendingGcs"/> distinct GCs). When it is full a GC is not queued, the drop
/// is counted and an overflow flag is set; once the worker has room it re-queues the agents' GCs in key order, a page at a time, so a
/// dropped GC is still decided and nothing starves. The model-call and commit paths never wait on this queue.
/// </para>
/// </summary>
public sealed partial class GcShadowConsumerHost(
    IGcNotificationSource notifications,
    IShadowAgentDirectory directory,
    ShadowConsumer consumer,
    NpgsqlDataSource dataSource,
    GcShadowConsumerOptions options,
    ILogger<GcShadowConsumerHost> logger,
    OutcomeLabelService? outcomes = null,
    PromotionConsumer? live = null) : BackgroundService
{
    private const string _membersSql = """
        SELECT principal_id FROM gc_member_current WHERE gc_id = $1 AND left_seq IS NULL AND principal_id = ANY($2)
        """;

    private const string _gcsSql = """
        SELECT DISTINCT gc_id FROM gc_member_current WHERE principal_id = ANY($1) AND left_seq IS NULL AND gc_id > $2
        ORDER BY gc_id LIMIT $3
        """;

    private readonly Channel<Guid> _queue = Channel.CreateBounded<Guid>(new BoundedChannelOptions(Math.Max(1, options.MaxPendingGcs))
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    private readonly HashSet<Guid> _pending = [];
    private readonly Lock _gate = new();
    private bool _overflow;
    private Guid _sweepAfter = Guid.Empty;
    private long _dropped;
    private long _overflowSweeps;

    /// <summary>Gauge: GCs waiting for a pass.</summary>
    public int Backlog
    {
        get
        {
            lock (_gate)
                return _pending.Count;
        }
    }

    /// <summary>Counter: notifications that found the queue full and were left to the overflow sweep.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Counter: overflow sweeps run.</summary>
    public long OverflowSweeps => Interlocked.Read(ref _overflowSweeps);

    /// <summary>Queues a GC for one pass. A GC already waiting is not queued twice. Never blocks; a full queue counts the drop.</summary>
    public void Enqueue(Guid gcId)
    {
        lock (_gate)
        {
            if (_pending.Contains(gcId))
                return;
            if (_pending.Count >= Math.Max(1, options.MaxPendingGcs))
            {
                _overflow = true;
                Interlocked.Increment(ref _dropped);
                return;
            }

            _pending.Add(gcId);
            _queue.Writer.TryWrite(gcId);
        }
    }

    /// <summary>Runs every queued pass until <paramref name="ct"/> is cancelled. Exposed so a test can drive the worker.</summary>
    public async Task RunWorkerAsync(CancellationToken ct)
    {
        await foreach (var gcId in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            lock (_gate)
                _pending.Remove(gcId);
            await RunGcAsync(gcId, ct).ConfigureAwait(false);
            await SweepOverflowAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>After an overflow, re-queues the agents' GCs from where the last sweep stopped, as many as the queue has room for.</summary>
    private async Task SweepOverflowAsync(CancellationToken ct)
    {
        int room;
        lock (_gate)
        {
            room = Math.Max(1, options.MaxPendingGcs) - _pending.Count;
            if (!_overflow || room < Math.Max(1, options.MaxPendingGcs) / 2)
                return;
        }

        try
        {
            var more = await EnqueueAgentGcsAsync(_sweepAfter, room, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _overflowSweeps);
            if (!more)
            {
                lock (_gate)
                {
                    _overflow = false;
                    _sweepAfter = Guid.Empty;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPassFailed(logger, ex, Guid.Empty);
        }
    }

    /// <summary>Runs one pass over a GC: every active member agent decides its pending messages.</summary>
    public async Task<int> RunGcAsync(Guid gcId, CancellationToken ct)
    {
        var recorded = 0;
        try
        {
            var agents = await directory.ListAsync(ct).ConfigureAwait(false);
            var members = await MemberAgentsAsync(gcId, [.. agents.Select(a => a.Agent.AgentId)], ct).ConfigureAwait(false);
            // Promotion is live only in defer mode, with every part of the guard in place (doc 13, "Modes"). Otherwise the pass is the shadow
            // pass, so a defer setting that is not (yet) allowed keeps measuring instead of doing nothing, and the default mode never
            // reaches the guard or the live consumer.
            var promote = options.Settings.Mode == SkimmerMode.Defer && live is not null
                && await live.IsLiveAsync(ct).ConfigureAwait(false);
            var shadowSettings = options.Settings.Mode == SkimmerMode.Defer ? options.Settings with { Mode = SkimmerMode.Shadow } : options.Settings;
            foreach (var entry in agents.Where(a => members.Contains(a.Agent.AgentId)))
            {
                recorded += promote
                    ? await live!.RunOnceAsync(gcId, entry.Agent, options.Settings, options.QueueDepthLimit, options.BatchSize, ct).ConfigureAwait(false)
                    : await consumer.RunOnceAsync(gcId, entry.Agent, shadowSettings, options.QueueDepthLimit, options.BatchSize, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPassFailed(logger, ex, gcId);
        }

        await LabelOutcomesAsync(gcId, ct).ConfigureAwait(false);
        return recorded;
    }

    /// <summary>
    /// Writes <c>outcome</c> labels for decisions of this GC whose attention window has closed (doc 13, "Measurement"). A failure is
    /// logged and never fails the pass: labels are measurement, not part of the gate.
    /// </summary>
    private async Task LabelOutcomesAsync(Guid gcId, CancellationToken ct)
    {
        if (outcomes is null)
            return;

        try
        {
            await outcomes.RunOnceAsync(gcId, TimeProvider.System.GetUtcNow(), options.BatchSize, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogOutcomeFailed(logger, ex, gcId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outcome labelling for GC {GcId} failed; the next pass retries.")]
    private static partial void LogOutcomeFailed(ILogger logger, Exception exception, Guid gcId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Shadow pass for GC {GcId} failed; the next notification retries from the cursor.")]
    private static partial void LogPassFailed(ILogger logger, Exception exception, Guid gcId);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var worker = RunWorkerAsync(stoppingToken);
        try
        {
            await foreach (var n in notifications.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                if (n.Reconnected)
                    await EnqueueAllAgentGcsAsync(stoppingToken).ConfigureAwait(false);
                else
                    Enqueue(n.GcId);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _queue.Writer.TryComplete();
            try
            {
                await worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>A listener reconnect may have missed any notification: queue every agent GC, paging so a full queue is swept later.</summary>
    private async Task EnqueueAllAgentGcsAsync(CancellationToken ct)
    {
        lock (_gate)
            _sweepAfter = Guid.Empty;
        var room = Math.Max(1, options.MaxPendingGcs);
        if (await EnqueueAgentGcsAsync(Guid.Empty, room, ct).ConfigureAwait(false))
        {
            lock (_gate)
                _overflow = true;
        }
    }

    /// <summary>Queues up to <paramref name="limit"/> GCs after <paramref name="after"/>; true when more may remain.</summary>
    private async Task<bool> EnqueueAgentGcsAsync(Guid after, int limit, CancellationToken ct)
    {
        var agents = await directory.ListAsync(ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(_gcsSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = [.. agents.Select(a => a.Agent.AgentId)] });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = after });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        var count = 0;
        var last = after;
        await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                last = reader.GetGuid(0);
                count++;
                Enqueue(last);
            }
        }

        lock (_gate)
            _sweepAfter = last;
        return count >= limit;
    }

    private async Task<HashSet<Guid>> MemberAgentsAsync(Guid gcId, Guid[] agentIds, CancellationToken ct)
    {
        var members = new HashSet<Guid>();
        if (agentIds.Length == 0)
            return members;

        await using var cmd = dataSource.CreateCommand(_membersSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = agentIds });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            members.Add(reader.GetGuid(0));
        return members;
    }
}
