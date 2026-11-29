namespace Bazaar.Server.Mail;

/// <summary>
/// An outbound message after encoding. <paramref name="MessageId"/> is the deterministic Message-ID for the idempotency key,
/// <paramref name="TextBody"/> is the plain-text body with the AI-agent footer, and <paramref name="Message"/> is the full
/// RFC 5322 message as bytes. Back ends that need a parsed message load these bytes through their own library.
/// </summary>
public sealed record EncodedMail(string MessageId, string TextBody, ReadOnlyMemory<byte> Message);

/// <summary>
/// Builds the MIME for one outbound mail (docs/design/22-email-subsystem.md, outbound step 3). Pure: no network, so every
/// back end shares the same output. The From header comes from the server's mailbox, never from the model.
/// </summary>
public interface IOutboundMimeEncoder
{
    /// <summary>Throws <see cref="ArgumentException"/> when the mail is malformed or the footer is empty.</summary>
    EncodedMail Encode(OutboundMail mail, string footer);
}
