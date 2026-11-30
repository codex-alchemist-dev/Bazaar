using MailKit.Security;

namespace Bazaar.Server.Mail.Generic;

/// <summary>Endpoints for one operator-named IMAP and SMTP provider. Holds no credentials (see <see cref="IMailCredentialSource"/>).</summary>
public sealed record ImapSmtpOptions(
    string ImapHost,
    int ImapPort,
    SecureSocketOptions ImapSecurity,
    string SmtpHost,
    int SmtpPort,
    SecureSocketOptions SmtpSecurity)
{
    /// <summary>The longest one send may take, connect to finish. Default 60 seconds; Validate caps it at 10 minutes.</summary>
    public TimeSpan OperationTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Rejects plain-text transports; the only exception is an explicit opt-in on loopback test servers.</summary>
    public void Validate(bool allowPlaintextLoopback = false)
    {
        if (string.IsNullOrWhiteSpace(ImapHost)) throw new InvalidOperationException("IMAP host is required.");
        if (string.IsNullOrWhiteSpace(SmtpHost)) throw new InvalidOperationException("SMTP host is required.");
        if (ImapPort is <= 0 or > 65535 || SmtpPort is <= 0 or > 65535) throw new InvalidOperationException("Ports must be 1 to 65535.");
        if (OperationTimeout <= TimeSpan.Zero || OperationTimeout > TimeSpan.FromMinutes(10))
        {
            throw new InvalidOperationException("The operation timeout must be above zero and at most 10 minutes.");
        }

        if (!allowPlaintextLoopback && (ImapSecurity == SecureSocketOptions.None || SmtpSecurity == SecureSocketOptions.None))
        {
            throw new InvalidOperationException("Mail transports must use TLS (StartTLS or implicit TLS).");
        }
    }
}
