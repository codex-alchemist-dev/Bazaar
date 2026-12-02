using Bazaar.Server.Constellation.Memory.Tools;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>
/// Records reads of another agent's private memory to the application log (ids and paths only, never note text). The agent memory tools
/// read only the calling agent's own area, so this is a safety net; the durable owner-read log is <c>constellation_memory_read_log</c>.
/// </summary>
public sealed partial class LoggingMemoryAccessLog(ILogger<LoggingMemoryAccessLog> logger) : IMemoryAccessLog
{
    /// <inheritdoc />
    public void Record(MemoryAccessEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        LogRead(entry.Reader, entry.Path, entry.Reason);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Memory read by {Reader} of {Path}: {Reason}.")]
    private partial void LogRead(string reader, string path, string reason);
}
