using System.Net;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Every log line of the module. Addresses arrive already redacted (see <c>MailAddresses.Redact</c>); credentials, user names and
/// message content are never parameters here.
/// </summary>
internal static partial class MailLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail connection from {Remote} refused: connection cap reached.")]
    public static partial void ConnectionRefused(this ILogger logger, IPAddress remote);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail session {Session} closed: command cap reached.")]
    public static partial void CommandCapReached(this ILogger logger, Guid session);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail session {Session} closed: too many failed logins.")]
    public static partial void TooManyFailedLogins(this ILogger logger, Guid session);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mailbox lookup failed for {Recipient}.")]
    public static partial void LookupFailed(this ILogger logger, Exception exception, string recipient);

    [LoggerMessage(Level = LogLevel.Error, Message = "Hand-over failed for {Recipient}.")]
    public static partial void HandOverFailed(this ILogger logger, Exception exception, string recipient);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recipient check failed for {Recipient}.")]
    public static partial void RecipientCheckFailed(this ILogger logger, Exception exception, string recipient);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A submitted message from {Sender} could not be parsed.")]
    public static partial void ParseFailed(this ILogger logger, Exception exception, string sender);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbound hand-over failed for {Sender}.")]
    public static partial void OutboundFailed(this ILogger logger, Exception exception, string sender);

    [LoggerMessage(Level = LogLevel.Error, Message = "The mailbox authenticator failed.")]
    public static partial void AuthenticatorFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mailbox lookup failed during login.")]
    public static partial void LoginLookupFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Mail session ended with an error: {Error}.")]
    public static partial void SessionError(this ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Built-in mail {Role} listener on {Endpoint}.")]
    public static partial void ListenerStarted(this ILogger logger, MailListenerRole role, IPEndPoint endpoint);

    [LoggerMessage(Level = LogLevel.Error, Message = "The built-in mail listeners failed to reconcile.")]
    public static partial void ReconcileFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The TLS certificate could not be loaded.")]
    public static partial void CertificateFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The built-in mail listeners could not bind.")]
    public static partial void BindFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "IMAP session {Session} closed: too many failed commands.")]
    public static partial void ImapTooManyFailedCommands(this ILogger logger, Guid session);

    [LoggerMessage(Level = LogLevel.Error, Message = "An IMAP command failed in the mailbox store ({Error}).")]
    public static partial void ImapCommandFailed(this ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Built-in mail IMAP listener on {Endpoint}.")]
    public static partial void ImapListenerStarted(this ILogger logger, IPEndPoint endpoint);

    [LoggerMessage(Level = LogLevel.Debug, Message = "An IMAP TLS handshake failed ({Error}).")]
    public static partial void ImapHandshakeFailed(this ILogger logger, string error);
}
