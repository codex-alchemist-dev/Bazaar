using Microsoft.Extensions.Logging;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>Log lines of the recovery routes. Case ids and fixed reasons only: never a nonce, a key, an assertion or the enrolment code.</summary>
internal static partial class OwnerRecoveryLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Recovery case {CaseId}: the alert was refused ({ErrorType}); the case is being rolled back.")]
    public static partial void AlertRefused(ILogger logger, string caseId, string errorType);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Recovery case {CaseId}: the roll-back after a refused alert failed; the case is still open.")]
    public static partial void RollbackFailed(ILogger logger, string caseId);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Recovery case {CaseId}: the alert for the cancel could not be sent ({ErrorType}).")]
    public static partial void CancelAlertFailed(ILogger logger, string caseId, string errorType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Recovery case {CaseId}: completed, but the new-device enrolment was not issued ({Status}).")]
    public static partial void EnrolmentNotIssued(ILogger logger, string caseId, string status);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "Recovery case {CaseId}: {Event}.")]
    public static partial void Step(ILogger logger, string caseId, string @event);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "A backup owner key was registered.")]
    public static partial void MemberRegistered(ILogger logger);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Owner recovery quorum set up: {Count} backup owners, threshold {Threshold}.")]
    public static partial void SetupDone(ILogger logger, int count, int threshold);

    [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Owner recovery setup failed ({ErrorType}); nothing was saved.")]
    public static partial void SetupFailed(ILogger logger, string errorType);
}
