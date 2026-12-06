using System.Security.Cryptography;
using System.Text;
using SmtpServer.Mail;

namespace Bazaar.Server.Mail.BuiltIn.Smtp;

/// <summary>Address normalising and log redaction. Addresses are personal data: they never reach a log in clear.</summary>
internal static class MailAddresses
{
    /// <summary>
    /// The lower-cased domain and local part of an SMTP mailbox, or null when it is not a plain <c>local@domain</c> (an IP-literal host,
    /// an empty part, a control character or a space). Anything odd is treated as "no such mailbox", never as a pass.
    /// </summary>
    public static (string Domain, string LocalPart)? Normalize(IMailbox? mailbox)
    {
        if (mailbox is null || string.IsNullOrEmpty(mailbox.User) || string.IsNullOrEmpty(mailbox.Host))
        {
            return null;
        }

        var domain = mailbox.Host.Trim().TrimEnd('.').ToLowerInvariant();
        var local = mailbox.User.Trim().ToLowerInvariant();
        if (domain.Length is 0 or > 255 || local.Length is 0 or > 64 || domain[0] == '[' || !IsPlain(domain) || !IsPlain(local))
        {
            return null;
        }

        return (domain, local);
    }

    /// <summary>Splits <c>local@domain</c> from a login name; null when it is not one.</summary>
    public static (string Domain, string LocalPart)? Parse(string? address)
    {
        if (string.IsNullOrEmpty(address) || address.Length > 320)
        {
            return null;
        }

        var at = address.LastIndexOf('@');
        return at <= 0 || at == address.Length - 1 ? null : Normalize(new Mailbox(address[..at], address[(at + 1)..]));
    }

    /// <summary>A short stable tag for logs: it correlates lines without showing the address.</summary>
    public static string Redact(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return "addr:none";
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(address.ToLowerInvariant()));
        return "addr:" + Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    private static bool IsPlain(string value)
    {
        foreach (var c in value)
        {
            if (c <= ' ' || c == 0x7f || c is '<' or '>' or '@' or '"' or ',' or ';' or ':' or '\\' or '(' or ')')
            {
                return false;
            }
        }

        return true;
    }
}
