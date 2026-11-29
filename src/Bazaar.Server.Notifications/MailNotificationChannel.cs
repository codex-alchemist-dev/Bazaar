using Bazaar.Server.Mail;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications;

/// <summary>
/// The mail channel of the notification registry (docs/design/94-notifications-channel-registry.md, "Scope of the extraction").
/// It sends one text notice from one agent mailbox through an <see cref="IMailBackend"/>. The idempotency key of the
/// notice is the mail's key, so the back end's own same-key rule (doc 22) agrees with the registry's.
/// </summary>
/// <remarks>
/// A notice whose text came from outside is refused here. Tier gating and taint for outbound mail belong to doc 22 (tiers
/// and approval); until that gate is wired to this channel, the adapter fails closed rather than send externally derived text.
/// The subject is fixed per channel by its configuration, because a notification request carries no subject.
/// </remarks>
public sealed class MailNotificationChannel(ChannelId id, MailboxRef from, string subject, IMailBackend backend)
    : INotificationChannel
{
    private readonly MailboxRef _from = from;
    private readonly string _subject = !string.IsNullOrWhiteSpace(subject)
        ? subject
        : throw new ArgumentException("A mail channel needs a subject.", nameof(subject));
    private readonly IMailBackend _backend = backend ?? throw new ArgumentNullException(nameof(backend));

    public ChannelId Id { get; } = id;

    public ChannelKind Kind { get; } = new("email");

    public async Task<DeliveryReceipt> SendAsync(NotificationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExternalSource)
        {
            throw new DeliveryFailedException(new DeliveryFailure(
                request.Key,
                "External text is refused until the outbound tier gate (doc 22) is wired.",
                Retryable: false,
                RetryAfter: null));
        }

        var mail = new OutboundMail(request.Key, _from, [request.Recipient], _subject, request.Text);
        var receipt = await _backend.SendAsync(mail, ct).ConfigureAwait(false);
        return new DeliveryReceipt(request.Key, receipt.BackendMessageId, receipt.AlreadySent);
    }
}
