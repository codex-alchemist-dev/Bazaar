using System.Threading.Channels;
using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// The bounded hand-off between <c>ILogger</c> calls and the file writer (doc 81 section 6.5). Writing never waits: when the buffer is
/// full the new entry is dropped and counted, so logging cannot stall the thing being logged. <see cref="DroppedCount"/> is the only
/// report of drops; the reserved error lane is not built.
/// </summary>
public sealed class ProgramLogBuffer
{
    private readonly Channel<ProgramLogEntry> _channel;
    private long _dropped;

    /// <summary>Creates a buffer that holds at most <paramref name="capacity"/> entries.</summary>
    /// <param name="capacity">The number of entries the buffer holds before it drops new ones.</param>
    public ProgramLogBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        // Wait mode with TryWrite: TryWrite never blocks, and it returns false exactly when the buffer is full.
        _channel = Channel.CreateBounded<ProgramLogEntry>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    /// <summary>The number of entries dropped because the buffer was full, since the buffer was created.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>The reader the writer drains.</summary>
    public ChannelReader<ProgramLogEntry> Reader => _channel.Reader;

    /// <summary>Queues an entry without waiting. Returns false, and counts a drop, when the buffer is full.</summary>
    /// <param name="entry">The entry to buffer.</param>
    public bool TryEnqueue(ProgramLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_channel.Writer.TryWrite(entry))
        {
            return true;
        }

        Interlocked.Increment(ref _dropped);
        return false;
    }
}
