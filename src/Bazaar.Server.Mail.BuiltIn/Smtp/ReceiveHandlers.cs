using System.Buffers;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace Bazaar.Server.Mail.BuiltIn.Smtp;

/// <summary>
/// Port 25 recipient rule: a recipient is accepted only when it is an active mailbox on an active <c>builtin_server</c> domain.
/// Everything else gets 550 at RCPT, so the server is not an open relay. A store failure is a temporary failure (451), never a pass.
/// </summary>
internal sealed class ReceiveMailboxFilter(IMailboxStore store, ILogger logger) : IMailboxFilter
{
    public Task<bool> CanAcceptFromAsync(ISessionContext context, IMailbox from, int size, CancellationToken cancellationToken) =>
        // Any sender, and the empty sender of a bounce, may send to a local mailbox.
        Task.FromResult(true);

    public async Task<bool> CanDeliverToAsync(ISessionContext context, IMailbox to, IMailbox from, CancellationToken cancellationToken)
    {
        var address = MailAddresses.Normalize(to);
        if (address is null)
        {
            return false;
        }

        try
        {
            var mailbox = await store.FindDeliverableAsync(address.Value.Domain, address.Value.LocalPart, cancellationToken).ConfigureAwait(false);
            return mailbox is not null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LookupFailed(ex, MailAddresses.Redact($"{to.User}@{to.Host}"));
            throw SessionGuard.Reply(451, "4.3.0 Temporary local problem, try again later");
        }
    }
}

/// <summary>Hands a message accepted on port 25 to the inbound pipeline, one <see cref="RawMail"/> per recipient mailbox.</summary>
internal sealed class ReceiveMessageStore(IMailboxStore store, IInboundMailSink sink, TimeProvider clock, ILogger logger) : IMessageStore
{
    /// <summary>The back end id carried on every <see cref="RawMail"/> from this module.</summary>
    public const string BackendId = "builtin";

    public async Task<SmtpResponse> SaveAsync(ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
    {
        var bytes = buffer.ToArray();
        var received = clock.GetUtcNow();
        var temporary = false;
        var accepted = 0;

        foreach (var to in transaction.To)
        {
            var address = MailAddresses.Normalize(to);
            if (address is null)
            {
                continue;
            }

            try
            {
                // Looked up again at hand-over: a mailbox closed during DATA gets nothing.
                var mailbox = await store.FindDeliverableAsync(address.Value.Domain, address.Value.LocalPart, cancellationToken).ConfigureAwait(false);
                if (mailbox is null)
                {
                    continue;
                }

                var raw = new RawMail(BackendId, mailbox.Address, bytes, received);
                var result = await sink.DeliverAsync(raw, cancellationToken).ConfigureAwait(false);
                switch (result.Outcome)
                {
                    case MailHandOverOutcome.Accepted:
                        accepted++;
                        break;
                    case MailHandOverOutcome.TemporaryFailure:
                        temporary = true;
                        break;
                    default:
                        // Refused for good: counted as not accepted.
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.HandOverFailed(ex, MailAddresses.Redact($"{to.User}@{to.Host}"));
                temporary = true;
            }
        }

        // A temporary failure anywhere asks the sender to retry the whole message; duplicates are normal and deduped downstream.
        if (temporary)
        {
            return new SmtpResponse((SmtpReplyCode)451, "4.3.0 Temporary local problem, try again later");
        }

        return accepted > 0 ? SmtpResponse.Ok : new SmtpResponse((SmtpReplyCode)554, "5.3.0 Message not accepted");
    }
}
