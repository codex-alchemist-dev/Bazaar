using System.Threading.Channels;

namespace Bazaar.Server.Narrative;

/// <summary>
/// The real sink (doc 76 sections 8.3 and 8.4). <see cref="Emit"/> is a bounded, non-blocking hand-over: it never throws and never
/// waits, so narrative loss cannot fail the caller. A full queue drops the oldest event and counts it (<see cref="Dropped"/>). One
/// writer task drains the queue into the store; a store failure is counted (<see cref="Failed"/>) and the event is lost, which is the
/// looser atomicity the doc accepts for this track. While <see cref="NarrativeOptions.Enabled"/> is false nothing is recorded.
/// </summary>
public sealed class QueuedNarrativeSink : INarrativeSink
{
    private readonly INarrativeStore _store;
    private readonly NarrativeOptions _options;
    private readonly Channel<NarrativeEvent> _queue;
    private long _dropped;
    private long _appended;
    private long _failed;
    private int _draining;
    private Task? _drain;

    /// <summary>Creates the sink over a store.</summary>
    public QueuedNarrativeSink(INarrativeStore store, NarrativeOptions options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _queue = Channel.CreateBounded<NarrativeEvent>(
            new BoundedChannelOptions(Math.Max(1, options.QueueMax)) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>Events dropped because the queue was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Events the store accepted.</summary>
    public long Appended => Interlocked.Read(ref _appended);

    /// <summary>Events lost because the store failed.</summary>
    public long Failed => Interlocked.Read(ref _failed);

    /// <summary>Events waiting to be written.</summary>
    public int Pending => _queue.Reader.Count;

    /// <inheritdoc />
    public void Emit(NarrativeEvent evt)
    {
        try
        {
            if (evt is null || !_options.Enabled)
            {
                return;
            }

            _queue.Writer.TryWrite(evt);
            StartDrain();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Narrative loss never fails the caller (doc 76 section 8.3).
            Interlocked.Increment(ref _failed);
        }
    }

    /// <summary>Waits until everything emitted so far has been written or lost. For shutdown, tests and the self-test.</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        while (true)
        {
            var drain = Volatile.Read(ref _drain);
            if (drain is { IsCompleted: false })
            {
                await drain.WaitAsync(ct).ConfigureAwait(false);
                continue;
            }

            if (_queue.Reader.Count == 0)
            {
                return;
            }

            StartDrain();
        }
    }

    private void StartDrain()
    {
        if (Interlocked.CompareExchange(ref _draining, 1, 0) == 0)
        {
            Volatile.Write(ref _drain, Task.Run(DrainAsync));
        }
    }

    private async Task DrainAsync()
    {
        while (_queue.Reader.TryRead(out var evt))
        {
            try
            {
                await _store.AppendAsync(evt, CancellationToken.None).ConfigureAwait(false);
                Interlocked.Increment(ref _appended);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Interlocked.Increment(ref _failed);
            }
        }

        Interlocked.Exchange(ref _draining, 0);
        if (_queue.Reader.Count > 0)
        {
            StartDrain();
        }
    }
}
