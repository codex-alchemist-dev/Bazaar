using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Rollout;

/// <summary>Log messages of the rollout module. Identifiers and fixed words only: never version text beyond the release id, never signal values.</summary>
internal static partial class RolloutLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Rollout store unavailable while {Action} {ReleaseId}.")]
    internal static partial void StoreUnavailable(ILogger logger, Exception exception, string action, string releaseId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Rollout store unavailable; no ring moves this tick.")]
    internal static partial void TickStoreUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Evaluating {ReleaseId} failed; it holds where it is.")]
    internal static partial void EvaluateFailed(ILogger logger, Exception exception, string releaseId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Release record {ReleaseId} could not be read; it holds where it is.")]
    internal static partial void RecordUnreadable(ILogger logger, string releaseId);

    [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Ring {Ring} of {ReleaseId} cleared but {Next} would not start ({Refusal}); it holds.")]
    internal static partial void NextRingWillNotStart(ILogger logger, string ring, string releaseId, string next, string? refusal);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "No cohort signal source is composed; {ReleaseId} holds in {Ring}.")]
    internal static partial void NoSignalSource(ILogger logger, string releaseId, string ring);

    [LoggerMessage(EventId = 7, Level = LogLevel.Error, Message = "The cohort signal source failed for {ReleaseId}; the ring holds.")]
    internal static partial void SignalSourceFailed(ILogger logger, Exception exception, string releaseId);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "No rollout alert sink is composed; {Kind} for {ReleaseId} was not delivered.")]
    internal static partial void NoAlertSink(ILogger logger, string kind, string releaseId);

    [LoggerMessage(EventId = 9, Level = LogLevel.Error, Message = "Delivering {Kind} for {ReleaseId} failed; it is retried on the next tick.")]
    internal static partial void AlertFailed(ILogger logger, Exception exception, string kind, string releaseId);

    [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "No audit log is composed; {Kind} for {ReleaseId} was not audited.")]
    internal static partial void NoAuditLog(ILogger logger, string kind, string releaseId);

    [LoggerMessage(EventId = 11, Level = LogLevel.Error, Message = "Auditing {Kind} for {ReleaseId} failed.")]
    internal static partial void AuditFailed(ILogger logger, Exception exception, string kind, string releaseId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Error, Message = "Rollout store unavailable; the offer for {ReleaseId} is refused.")]
    internal static partial void OfferStoreUnavailable(ILogger logger, Exception exception, string releaseId);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "The rollout driver is not composed (no store); no build is evaluated.")]
    internal static partial void DriverNotComposed(ILogger logger);

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "Rollout {ReleaseId}: {Outcome}.")]
    internal static partial void Moved(ILogger logger, string releaseId, string outcome);

    [LoggerMessage(EventId = 15, Level = LogLevel.Error, Message = "The rollout evaluation pass failed; the next pass retries.")]
    internal static partial void PassFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 16, Level = LogLevel.Warning, Message = "The SBOM gate holds {ReleaseId} in its ring: {Reason}.")]
    internal static partial void PromotionHeld(ILogger logger, string releaseId, string reason);

    [LoggerMessage(EventId = 16, Level = LogLevel.Error, Message = "The rollback request for {ReleaseId} failed; it is retried on the next tick.")]
    internal static partial void RollbackFailed(ILogger logger, Exception exception, string releaseId);
}
