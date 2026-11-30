using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Components.Backup.Http;

/// <summary>Log lines of the restore routes. They carry ids and exception type names only, never a passphrase, a path or exception text.</summary>
internal static partial class RestoreLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The restore wizard could not be created ({ErrorType}).")]
    internal static partial void CreateFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The recovery case could not be loaded ({ErrorType}).")]
    internal static partial void CaseFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Enabling writes failed ({ErrorType}).")]
    internal static partial void ConfirmFailed(ILogger logger, string errorType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Restore {RestoreId} stopped with {ErrorType}.")]
    internal static partial void RunFailed(ILogger logger, string restoreId, string errorType);
}
