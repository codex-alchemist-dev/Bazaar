using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// Idempotent request layer (doc 02 WP7). A request id is the idempotency key, scoped to the principal and device: a retry with
/// the same id gets the original reply and never runs the handler twice, and a retry that arrives while the first
/// is still running waits for it. Server faults (<c>internal</c>) and cancellations are not remembered, so the
/// client may retry them. Ids are kept for <c>wire.request_id_retention_h</c>, and the remembered replies are bounded in bytes
/// (<c>wire.idempotency_cache_max_mib</c>): past the cap the oldest completed ids are forgotten first, counted in
/// <see cref="Evicted"/>. A retry of a forgotten id runs the handler again, which is the price of a bounded cache.
/// </summary>
public sealed class IdempotentRequestExecutor
{
    private static readonly TimeSpan _sweepEvery = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(Guid Principal, string Device, string Id), Entry> _entries = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _retention;
    private readonly long _maxBytes;
    private readonly Queue<(Guid, string, string)> _order = new();
    private readonly Lock _gate = new();
    private long _bytes;
    private long _evicted;
    private long _lastSweepTicks;

    private const int _entryOverheadBytes = 256;

    /// <summary>Creates the executor.</summary>
    public IdempotentRequestExecutor(IOptions<WireOptions> options, TimeProvider time)
    {
        _time = time;
        _retention = TimeSpan.FromHours(options.Value.RequestIdRetentionH);
        _maxBytes = Math.Max(1, options.Value.IdempotencyCacheMaxMib) * 1024L * 1024L;
        _lastSweepTicks = time.GetUtcNow().UtcTicks;
    }

    /// <summary>Number of ids currently remembered (for tests and the status page).</summary>
    public int Count => _entries.Count;

    /// <summary>Gauge: bytes of replies currently remembered.</summary>
    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>Counter: remembered ids dropped early because the byte cap was reached.</summary>
    public long Evicted => Interlocked.Read(ref _evicted);

    /// <summary>
    /// Runs <paramref name="execute"/> once per (principal, device, id) and returns its reply for every call. The principal is part of
    /// the key because the device id comes from the client's hello: another principal that claims the same device id must not be
    /// handed this principal's replies.
    /// </summary>
    public async ValueTask<WireReply> ExecuteAsync(
        Guid principalId,
        string deviceId,
        string requestId,
        Func<CancellationToken, ValueTask<WireReply>> execute,
        CancellationToken cancellationToken)
    {
        Sweep();
        var key = (principalId, deviceId, requestId);
        while (true)
        {
            var created = new Entry();
            var entry = _entries.GetOrAdd(key, created);
            if (!ReferenceEquals(entry, created))
            {
                try
                {
                    return await entry.Reply.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // The first attempt was cancelled and forgotten; take over.
                    continue;
                }
            }

            try
            {
                var reply = await execute(cancellationToken).ConfigureAwait(false);
                if (reply.IsRetryable)
                {
                    Forget(key, entry);
                    entry.Reply.TrySetResult(reply);
                }
                else
                {
                    entry.CompletedAtTicks = _time.GetUtcNow().UtcTicks;
                    entry.Bytes = reply.Payload.Length + _entryOverheadBytes;
                    entry.Reply.TrySetResult(reply);
                    Account(key, entry);
                }

                return reply;
            }
            catch (OperationCanceledException)
            {
                Forget(key, entry);
                entry.Reply.TrySetCanceled(CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                Forget(key, entry);
                entry.Reply.TrySetException(ex);
                throw;
            }
        }
    }

    private void Forget((Guid, string, string) key, Entry entry)
    {
        if (_entries.TryRemove(new KeyValuePair<(Guid, string, string), Entry>(key, entry)) && entry.Bytes > 0)
            Interlocked.Add(ref _bytes, -entry.Bytes);
    }

    private void Account((Guid, string, string) key, Entry entry)
    {
        Interlocked.Add(ref _bytes, entry.Bytes);
        lock (_gate)
        {
            _order.Enqueue(key);
            while (Interlocked.Read(ref _bytes) > _maxBytes && _order.TryDequeue(out var oldest))
            {
                if (_entries.TryGetValue(oldest, out var old) && old.CompletedAtTicks != 0)
                {
                    Forget(oldest, old);
                    Interlocked.Increment(ref _evicted);
                }
            }
        }
    }

    private void Sweep()
    {
        var now = _time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastSweepTicks);
        if (now - last < _sweepEvery.Ticks || Interlocked.CompareExchange(ref _lastSweepTicks, now, last) != last)
        {
            return;
        }

        var cutoff = now - _retention.Ticks;
        foreach (var pair in _entries)
        {
            var completed = Interlocked.Read(ref pair.Value.CompletedAtTicks);
            if (completed != 0 && completed < cutoff)
            {
                Forget(pair.Key, pair.Value);
            }
        }
    }

    private sealed class Entry
    {
        public readonly TaskCompletionSource<WireReply> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long CompletedAtTicks;
        public long Bytes;
    }
}
