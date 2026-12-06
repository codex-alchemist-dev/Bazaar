using System.Threading.Channels;
using Bazaar.Server.ProgramLogs.Abstractions;
using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs;

/// <summary>
/// The bounded hand-off between <c>ILogger</c> calls and the file writer (doc 81 section 6.5). Writing never waits. Ordinary entries are
/// dropped and counted when the normal lane is full. Warning-and-above entries and any entry with an exception may also use a reserved
/// lane; when that is full too, the entry is written synchronously to the emergency folder and to standard error, so an exception is never
/// dropped for volume. <see cref="DroppedCount"/> counts only entries that were lost.
/// </summary>
public sealed class ProgramLogBuffer
{
    private static readonly RedactionPipeline _emergencyRedaction = new([new SecretRedactionRule()]);

    private readonly Channel<ProgramLogEntry> _channel;
    private readonly int _normalCapacity;
    private readonly string? _emergencyRoot;
    private long _dropped;
    private long _emergency;

    /// <summary>Creates a buffer with a normal lane of <paramref name="capacity"/> entries and a reserved lane of <paramref name="reservedForErrors"/>.</summary>
    /// <param name="capacity">The number of entries the normal lane holds before it drops new ordinary ones.</param>
    /// <param name="reservedForErrors">Extra room used only by Warning-and-above entries and entries with an exception.</param>
    /// <param name="emergencyRoot">Folder for the synchronous fallback when both lanes are full. Null means standard error only.</param>
    public ProgramLogBuffer(int capacity, int reservedForErrors = 0, string? emergencyRoot = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedForErrors);
        _normalCapacity = capacity;
        _emergencyRoot = emergencyRoot;
        // Wait mode with TryWrite: TryWrite never blocks, and it returns false exactly when the buffer is full.
        _channel = Channel.CreateBounded<ProgramLogEntry>(new BoundedChannelOptions(capacity + reservedForErrors)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    /// <summary>The number of entries lost because the buffer was full, since the buffer was created.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>The number of entries that overflowed both lanes and went to the emergency fallback.</summary>
    public long EmergencyCount => Interlocked.Read(ref _emergency);

    /// <summary>The reader the writer drains.</summary>
    public ChannelReader<ProgramLogEntry> Reader => _channel.Reader;

    /// <summary>Queues an entry without waiting. Returns false when the entry was not queued (dropped, or sent to the emergency fallback).</summary>
    /// <param name="entry">The entry to buffer.</param>
    public bool TryEnqueue(ProgramLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var priority = entry.Exception is not null || entry.Level >= ProgramLogLevel.Warning;
        if ((priority || _channel.Reader.Count < _normalCapacity) && _channel.Writer.TryWrite(entry))
        {
            return true;
        }

        if (priority)
        {
            WriteEmergency(entry);
        }
        else
        {
            Interlocked.Increment(ref _dropped);
        }

        return false;
    }

    private void WriteEmergency(ProgramLogEntry entry)
    {
        Interlocked.Increment(ref _emergency);
#pragma warning disable CA1031 // The logger must never throw into the caller (doc 81 section 6.5).
        try
        {
            var line = ProgramLogJson.ToLine(_emergencyRedaction.Redact(entry));
            Console.Error.Write(System.Text.Encoding.UTF8.GetString(line.Span));
            if (_emergencyRoot is not null)
            {
                Directory.CreateDirectory(_emergencyRoot);
                var file = Path.Combine(_emergencyRoot, entry.Timestamp.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".jsonl");
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(line.Span);
            }
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _dropped);
        }
#pragma warning restore CA1031
    }
}
