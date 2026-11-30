using Microsoft.Extensions.Logging;

namespace Bazaar.Server.HardwareProbe;

/// <summary>Log messages of the hardware probe. They carry ids and exception type names only: a driver string or an exception message is never logged.</summary>
internal static partial class HardwareLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Hardware provider {Provider} failed ({Type}).")]
    public static partial void ProviderFailed(ILogger logger, string provider, string type);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Hardware audit write failed ({Type}).")]
    public static partial void AuditFailed(ILogger logger, string type);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "A drift event sink failed ({Type}).")]
    public static partial void SinkFailed(ILogger logger, string type);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The scheduled hardware probe failed ({Type}).")]
    public static partial void ScheduledProbeFailed(ILogger logger, string type);
}
