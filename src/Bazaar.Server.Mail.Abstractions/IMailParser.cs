namespace Bazaar.Server.Mail.Parsing;

/// <summary>
/// Parses one raw message into <see cref="ParsedMail"/>. Implementations enforce <see cref="MailLimits"/> and never trust
/// the content they read (docs/design/22-email-subsystem.md, inbound step 2). The MIME library sits behind this contract,
/// in a provider project (Bazaar.Server.Mail.MimeKit).
/// </summary>
public interface IMailParser
{
    /// <summary>Throws <see cref="MailLimitException"/> when a hard limit trips; the message is then held, never partly processed.</summary>
    ParsedMail Parse(ReadOnlyMemory<byte> raw);
}
