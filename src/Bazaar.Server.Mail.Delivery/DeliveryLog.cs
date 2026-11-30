using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>Every log line of the module. Message ids are internal GUIDs; addresses, subjects, bodies and links are never parameters.</summary>
internal static partial class DeliveryLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Inbound mail delivery failed; the sender is asked to retry.")]
    public static partial void DeliveryFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail message {MessageId} stays held: the reader did not accept it.")]
    public static partial void HeldAfterReader(this ILogger logger, Guid messageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mail message {MessageId} stays held: the reader or the inbox GC step failed.")]
    public static partial void ReaderStepFailed(this ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "A mail submission could not be sent; the client is asked to retry.")]
    public static partial void SubmissionFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A mail submission needs the owner's approval and no approval path is composed; it is deferred.")]
    public static partial void SubmissionNeedsApproval(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A mail submission has no sending back end; it is deferred.")]
    public static partial void NoBackend(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The held-mail sweeper could not list or count held mail; it tries again next pass.")]
    public static partial void SweepListFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A held-mail sweeper pass failed; it tries again next pass.")]
    public static partial void SweepFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Retrying held mail message {MessageId} failed; it stays held.")]
    public static partial void RetryFailed(this ILogger logger, Exception exception, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Held mail message {MessageId} could not be read back; it stays held.")]
    public static partial void HeldMailUnreadable(this ILogger logger, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Held mail message {MessageId} has no route (no agent mapped to its mailbox); it stays held.")]
    public static partial void HeldMailNoRoute(this ILogger logger, Guid messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Held mail message {MessageId} used its last retry ({Attempts} attempts) and stays held; it needs the operator.")]
    public static partial void HeldMailExhausted(this ILogger logger, Guid messageId, int attempts);
}
