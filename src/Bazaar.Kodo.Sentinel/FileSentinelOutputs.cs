using System.Text.Json;
using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// Writes <c>kodo.sentinel.status.json</c> into the data directory (doc 46 section 7.8), by temp file and rename so a reader never
/// sees half a file. It is the only thing the sentinel serves: there is no network listener (section 5.2).
/// </summary>
public sealed class FileSentinelStatusFile(string dataRoot) : ISentinelStatusFile
{
    private readonly string _path = Path.Combine(Path.GetFullPath(dataRoot), SentinelLayout.StatusFileName);

    /// <inheritdoc />
    public void Replace(ReadOnlyMemory<byte> bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes.Span);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, _path, overwrite: true);
    }
}

/// <summary>The sentinel's own journal: one JSON object per line in the data directory, append only (doc 46 sections 7.1 and 7.8).</summary>
public sealed class JsonLinesSentinelJournal(string dataRoot) : ISentinelJournal
{
    /// <summary>The journal's file name.</summary>
    public const string FileName = "kodo.sentinel.journal.jsonl";

    private readonly string _path = Path.Combine(Path.GetFullPath(dataRoot), FileName);
    private readonly object _gate = new();

    /// <inheritdoc />
    public void Append(SentinelJournalEvent sentinelEvent)
    {
        ArgumentNullException.ThrowIfNull(sentinelEvent);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("at", sentinelEvent.At);
            writer.WriteString("kind", sentinelEvent.Kind);
            writer.WriteString("fromSlot", sentinelEvent.FromSlot);
            writer.WriteString("toSlot", sentinelEvent.ToSlot);
            writer.WriteString("cause", sentinelEvent.Cause);
            writer.WriteString("detail", sentinelEvent.Detail);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
            stream.Flush(flushToDisk: true);
        }
    }
}
