using Microsoft.Extensions.Logging;

namespace Bazaar.Server.ProgramLogs.Tests;

/// <summary>Generated logger calls for the tests, so every call site uses a LoggerMessage delegate (CA1848).</summary>
internal static partial class TestLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "disk almost full for {Share}")]
    public static partial void DiskFull(ILogger logger, string share);

    [LoggerMessage(Level = LogLevel.Error, Message = "sync failed")]
    public static partial void SyncFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Text}")]
    public static partial void Warn(ILogger logger, string text);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Text}")]
    public static partial void Info(ILogger logger, string text);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Text}")]
    public static partial void Debug(ILogger logger, string text);
}
