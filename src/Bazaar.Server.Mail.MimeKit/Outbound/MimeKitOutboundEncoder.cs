using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Mail;
using MimeKit;

namespace Bazaar.Server.Mail.MimeKit;

/// <summary>
/// MimeKit implementation of <see cref="IOutboundMimeEncoder"/>. Pure: no network, so every back end shares the same output.
/// The From header comes from the server's mailbox, never from the model (doc 22, outbound step 3).
/// The AI-agent footer is required and cannot be left empty (doc 22, outbound step 3; setting mail.footer.wording).
/// </summary>
public sealed class MimeKitOutboundEncoder : IOutboundMimeEncoder
{
    public EncodedMail Encode(OutboundMail mail, string footer)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (string.IsNullOrWhiteSpace(mail.Key)) throw new ArgumentException("Idempotency key is required.", nameof(mail));
        if (string.IsNullOrWhiteSpace(footer)) throw new ArgumentException("The AI-agent footer cannot be empty.", nameof(footer));
        if (mail.To.Count == 0) throw new ArgumentException("At least one recipient is required.", nameof(mail));
        if (mail.Subject.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("Subject cannot contain line breaks.", nameof(mail));

        var messageId = MessageIdFor(mail.Key, mail.From.Domain);
        var text = mail.TextBody.TrimEnd() + "\n\n-- \n" + footer.Trim() + "\n";

        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(mail.From.Address));
        foreach (var to in mail.To)
        {
            message.To.Add(MailboxAddress.Parse(to));
        }

        message.Subject = mail.Subject;
        message.MessageId = messageId;
        message.Body = new TextPart("plain") { Text = text };

        using var buffer = new MemoryStream();
        message.WriteTo(buffer);
        return new EncodedMail(messageId, text, buffer.ToArray());
    }

    /// <summary>Deterministic Message-ID without angle brackets (MimeKit adds them on write): a hash keeps the raw key out of headers.</summary>
    public static string MessageIdFor(string key, string domain)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return $"{Convert.ToHexString(digest).ToLowerInvariant()}@{domain}";
    }
}
