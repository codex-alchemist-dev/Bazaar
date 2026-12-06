using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Alerts;

internal static partial class AlertLog
{
    [LoggerMessage(EventId = 9601, Level = LogLevel.Warning, Message = "Alert publish from {Producer} refused: over {Cap} per minute.")]
    public static partial void PublishRefused(ILogger logger, string producer, int cap);

    [LoggerMessage(EventId = 9602, Level = LogLevel.Error, Message = "An alert subscriber failed on {Kind} for alert {AlertId}.")]
    public static partial void SubscriberFailed(ILogger logger, Exception ex, string kind, Guid alertId);

    [LoggerMessage(EventId = 9603, Level = LogLevel.Error, Message = "Reminder pass failed for alert {AlertId}; the others continue.")]
    public static partial void PassFailed(ILogger logger, Exception ex, Guid alertId);

    [LoggerMessage(EventId = 9606, Level = LogLevel.Error, Message = "An alert reminder sink failed for target {Target}.")]
    public static partial void SinkFailed(ILogger logger, Exception ex, string target);

    [LoggerMessage(EventId = 9604, Level = LogLevel.Warning, Message = "The Jobs module is absent: alert reminders run on an in-process timer and may be late after a restart.")]
    public static partial void NoJobs(ILogger logger);

    [LoggerMessage(EventId = 9605, Level = LogLevel.Error, Message = "The alert reminder pass failed; the next tick tries again.")]
    public static partial void TickFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9607, Level = LogLevel.Warning, Message = "The alert settings could not be read; the last good values stay in force.")]
    public static partial void SettingsRefreshFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 9608, Level = LogLevel.Warning, Message = "A change of alerts.tiers waits: {Count} live alerts hold a tier the new set drops.")]
    public static partial void TierChangeWaits(ILogger logger, int count);

    [LoggerMessage(EventId = 9609, Level = LogLevel.Warning, Message = "Alert reminder over channel {Channel} failed (retryable {Retryable}).")]
    public static partial void ChannelFailed(ILogger logger, string channel, bool retryable);

    [LoggerMessage(EventId = 9610, Level = LogLevel.Error, Message = "Alert reminder over channel {Channel} raised an error.")]
    public static partial void ChannelFaulted(ILogger logger, Exception ex, string channel);
}
