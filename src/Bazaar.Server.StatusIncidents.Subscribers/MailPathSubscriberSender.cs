using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Delivery;

namespace Bazaar.Server.StatusIncidents.Subscribers;

/// <summary>The default sender: nothing is bound, so nothing is sent (fail closed).</summary>
public sealed class UnavailableSubscriberMailSender : ISubscriberMailSender
{
    public ValueTask<SubscriberSendOutcome> SendAsync(SubscriberMessage message, CancellationToken ct) =>
        ValueTask.FromResult(SubscriberSendOutcome.Unavailable);
}

/// <summary>
/// Sends through doc 22's external mail path: the outbound tier gate decides first (the shipped gate holds everything for the owner),
/// then the back end that serves the sender mailbox sends, idempotent by the delivery key. The sender mailbox is the operator's own
/// (<c>Bazaar:StatusIncidents:Subscribers:FromAddress</c>, any domain; none is hardcoded). Without a valid mailbox, a back end or an
/// <c>Allow</c> from the gate, nothing is sent.
/// </summary>
public sealed class MailPathSubscriberSender(
    MailboxRef? from,
    IOutboundTierGate gate,
    IOutboundBackendResolver backends) : ISubscriberMailSender
{
    public const string FromAddressKey = "Bazaar:StatusIncidents:Subscribers:FromAddress";

    /// <summary>Reads <c>local@domain</c> into a mailbox, or null when the text is not one.</summary>
    public static MailboxRef? ParseFrom(string? address)
    {
        if (SubscriberList.Normalise(address) is not { } text)
        {
            return null;
        }

        var at = text.IndexOf('@', StringComparison.Ordinal);
        return new MailboxRef(text[(at + 1)..], text[..at]);
    }

    public async ValueTask<SubscriberSendOutcome> SendAsync(SubscriberMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (from is not { } mailbox || backends.Resolve(mailbox) is not { } backend)
        {
            return SubscriberSendOutcome.Unavailable;
        }

        var mail = new OutboundMail(message.DeliveryKey, mailbox, [message.To], message.Subject, message.TextBody);
        switch (await gate.CheckAsync(mail, ct).ConfigureAwait(false))
        {
            case OutboundGateOutcome.Allow:
                break;
            case OutboundGateOutcome.NeedsApproval:
                return SubscriberSendOutcome.Held;
            default:
                return SubscriberSendOutcome.Refused;
        }

        var receipt = await backend.SendAsync(mail, ct).ConfigureAwait(false);
        return receipt.AlreadySent ? SubscriberSendOutcome.AlreadySent : SubscriberSendOutcome.Sent;
    }
}
