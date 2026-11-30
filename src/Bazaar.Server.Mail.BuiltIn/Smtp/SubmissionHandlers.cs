using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace Bazaar.Server.Mail.BuiltIn.Smtp;

/// <summary>Property keys the submission handlers share on the session context.</summary>
internal static class SubmissionKeys
{
    /// <summary>The <see cref="MailboxRef"/> the session authenticated as.</summary>
    public const string Mailbox = "bazaar.mail.mailbox";

    /// <summary>Failed logins on this connection.</summary>
    public const string FailedAuth = "bazaar.mail.failed_auth";
}

/// <summary>
/// Submission sender and recipient rules. The envelope sender must be the authenticated mailbox (From is forced: the message is
/// rebuilt from it, so a forged From header never leaves). A recipient that is itself a Bazaar address is refused: Bazaar to Bazaar
/// mail stays in GCs.
/// </summary>
internal sealed class SubmissionMailboxFilter(IMailboxStore store, ILogger logger) : IMailboxFilter
{
    public Task<bool> CanAcceptFromAsync(ISessionContext context, IMailbox from, int size, CancellationToken cancellationToken)
    {
        var sender = MailAddresses.Normalize(from);
        if (!context.Authentication.IsAuthenticated
            || sender is null
            || !context.Properties.TryGetValue(SubmissionKeys.Mailbox, out var box)
            || box is not MailboxRef authenticated
            || !string.Equals(authenticated.Domain, sender.Value.Domain, StringComparison.Ordinal)
            || !string.Equals(authenticated.LocalPart, sender.Value.LocalPart, StringComparison.Ordinal))
        {
            throw SessionGuard.Reply(553, "5.7.1 Sender address is not the authenticated mailbox");
        }

        return Task.FromResult(true);
    }

    public async Task<bool> CanDeliverToAsync(ISessionContext context, IMailbox to, IMailbox from, CancellationToken cancellationToken)
    {
        if (!context.Authentication.IsAuthenticated)
        {
            throw SessionGuard.Reply(530, "5.7.0 Authentication required");
        }

        var address = MailAddresses.Normalize(to);
        if (address is null)
        {
            return false;
        }

        try
        {
            if (await store.IsBazaarAddressAsync(address.Value.Domain, address.Value.LocalPart, cancellationToken).ConfigureAwait(false))
            {
                throw SessionGuard.Reply(550, "5.7.1 Mail between Bazaar addresses is not relayed");
            }

            return true;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or SmtpResponseException))
        {
            logger.RecipientCheckFailed(ex, MailAddresses.Redact($"{to.User}@{to.Host}"));
            throw SessionGuard.Reply(451, "4.3.0 Temporary local problem, try again later");
        }
    }
}

/// <summary>
/// Turns a submitted message into an <see cref="OutboundMail"/> and hands it to the outbound path. The parser (the MimeKit provider) is
/// optional: without one every submission is deferred (451). From is the authenticated mailbox, the recipients are the envelope, and
/// only plain text is carried: an attachment or an HTML-only body is refused (554) rather than silently dropped.
/// </summary>
internal sealed class SubmissionMessageStore(IMailParser? parser, IMailSubmissionSink sink, ILogger logger) : IMessageStore
{
    public async Task<SmtpResponse> SaveAsync(ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
    {
        if (!context.Properties.TryGetValue(SubmissionKeys.Mailbox, out var box) || box is not MailboxRef from)
        {
            return new SmtpResponse((SmtpReplyCode)530, "5.7.0 Authentication required");
        }

        if (parser is null)
        {
            return new SmtpResponse((SmtpReplyCode)451, "4.3.0 Temporary local problem, try again later");
        }

        var bytes = buffer.ToArray();
        ParsedMail parsed;
        try
        {
            parsed = parser.Parse(bytes);
        }
        catch (MailLimitException)
        {
            return new SmtpResponse((SmtpReplyCode)554, "5.6.0 Message exceeds a content limit");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.ParseFailed(ex, MailAddresses.Redact(from.Address));
            return new SmtpResponse((SmtpReplyCode)554, "5.6.0 Message could not be read");
        }

        if (parsed.Attachments.Count > 0 || (string.IsNullOrEmpty(parsed.TextBody) && !string.IsNullOrEmpty(parsed.HtmlBody)))
        {
            return new SmtpResponse((SmtpReplyCode)554, "5.6.0 Only plain text messages without attachments are accepted");
        }

        var recipients = transaction.To
            .Select(t => MailAddresses.Normalize(t))
            .Where(a => a is not null)
            .Select(a => $"{a!.Value.LocalPart}@{a.Value.Domain}")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (recipients.Length == 0)
        {
            return SmtpResponse.NoValidRecipientsGiven;
        }

        var outbound = new OutboundMail(IdempotencyKey(from, parsed, bytes), from, recipients, parsed.Subject ?? string.Empty, parsed.TextBody ?? string.Empty);
        try
        {
            var result = await sink.SubmitAsync(outbound, cancellationToken).ConfigureAwait(false);
            return result.Outcome switch
            {
                MailHandOverOutcome.Accepted => SmtpResponse.Ok,
                MailHandOverOutcome.TemporaryFailure => new SmtpResponse((SmtpReplyCode)451, "4.3.0 Temporary local problem, try again later"),
                _ => new SmtpResponse((SmtpReplyCode)554, "5.7.1 Message refused"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.OutboundFailed(ex, MailAddresses.Redact(from.Address));
            return new SmtpResponse((SmtpReplyCode)451, "4.3.0 Temporary local problem, try again later");
        }
    }

    /// <summary>A resubmission of the same message by the same mailbox maps to the same key, so it sends once (doc 22 outbound step 4).</summary>
    private static string IdempotencyKey(MailboxRef from, ParsedMail parsed, byte[] bytes)
    {
        var identity = string.IsNullOrWhiteSpace(parsed.MessageId) ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : parsed.MessageId.Trim();
        return "builtin:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{from.Address}\n{identity}")));
    }
}

/// <summary>
/// Login check for submission. It refuses addresses that already failed too often, counts failures per connection and per address,
/// closes the connection at the per-connection cap, and accepts a login only for a mailbox that is deliverable on this server.
/// The reply never says why a login failed. Secrets and user names are never logged.
/// </summary>
internal sealed class SubmissionUserAuthenticator(
    IMailboxAuthenticator authenticator,
    IMailboxStore store,
    Limits.AuthFailureLimiter limiter,
    BuiltInListenerOptions options,
    ILogger logger) : IUserAuthenticator
{
    public async Task<bool> AuthenticateAsync(ISessionContext context, string user, string password, CancellationToken cancellationToken)
    {
        var remote = context.Properties.TryGetValue(Net.GuardedListenerFactory.RemoteKey, out var r) ? r as System.Net.IPAddress : null;
        if (remote is not null && limiter.IsBlocked(remote))
        {
            // Not asked at all: a blocked address learns nothing and costs nothing.
            Fail(context, remote, countAgainstAddress: false);
            return false;
        }

        MailboxAuthResult result;
        try
        {
            result = await authenticator.VerifyAsync(new MailboxAuthAttempt(user, password, remote), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.AuthenticatorFailed(ex);
            result = MailboxAuthResult.Denied;
        }

        if (result.Mailbox is { } mailbox)
        {
            try
            {
                var local = await store.FindDeliverableAsync(mailbox.Domain.ToLowerInvariant(), mailbox.LocalPart.ToLowerInvariant(), cancellationToken).ConfigureAwait(false);
                if (local is not null)
                {
                    context.Properties[SubmissionKeys.Mailbox] = local.Address;
                    return true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LoginLookupFailed(ex);
            }
        }

        Fail(context, remote, countAgainstAddress: true);
        return false;
    }

    private void Fail(ISessionContext context, System.Net.IPAddress? remote, bool countAgainstAddress)
    {
        if (countAgainstAddress && remote is not null)
        {
            limiter.RecordFailure(remote);
        }

        var failures = context.Properties.TryGetValue(SubmissionKeys.FailedAuth, out var f) && f is int n ? n + 1 : 1;
        context.Properties[SubmissionKeys.FailedAuth] = failures;
        if (failures >= options.MaxFailedAuthPerConnection)
        {
            logger.TooManyFailedLogins(context.SessionId);
            SessionGuard.CloseConnection(context);
        }
    }
}
