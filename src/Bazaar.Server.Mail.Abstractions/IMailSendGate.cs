namespace Bazaar.Server.Mail;

/// <summary>
/// A check the send path makes before it sends a message that has no receipt yet. Any number may be registered; a message is sent only when
/// every gate allows it, so a module can hold all outbound mail (for example while an incident freezes risky changes) without the mail
/// module knowing why. A held message is not sent and nothing is recorded, so the caller's retry with the same idempotency key sends it once
/// the gate opens. A key that already has a receipt still returns that receipt. A gate that throws holds the send (fail closed).
/// </summary>
public interface IMailSendGate
{
    /// <summary>Whether a new message may be sent now.</summary>
    ValueTask<bool> MaySendAsync(CancellationToken ct);
}

/// <summary>Raised by the send path when an <see cref="IMailSendGate"/> holds a message. Nothing was sent and nothing was recorded.</summary>
public sealed class MailSendHeldException : InvalidOperationException
{
    /// <summary>Creates the exception with a fixed message (never message content).</summary>
    public MailSendHeldException()
        : base("Outbound mail is held; the message was not sent and may be retried with the same key.")
    {
    }
}
