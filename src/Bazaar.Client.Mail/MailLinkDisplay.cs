namespace Bazaar.Client.Mail;

/// <summary>
/// A link in a message, shown as text. The real host (in its ASCII form, so a look-alike name is visible) and the full address
/// are both shown as plain text. Nothing fetches, opens or resolves a link: there is no command on it, and a view must use a
/// plain text control for it.
/// </summary>
public sealed class MailLinkDisplay
{
    private MailLinkDisplay(string host, string url, bool isWebLink)
    {
        Host = host;
        Url = url;
        IsWebLink = isWebLink;
    }

    /// <summary>The host in ASCII form, or <c>unknown host</c> when the text is not a web address.</summary>
    public string Host { get; }

    /// <summary>The full address, cleaned, as plain text.</summary>
    public string Url { get; }

    /// <summary>True for a parsed <c>http</c> or <c>https</c> address. Any other text is shown but marked as not a web link.</summary>
    public bool IsWebLink { get; }

    /// <summary>What a view shows: <c>host: full address</c>.</summary>
    public string Display => $"{Host}: {Url}";

    public static MailLinkDisplay Create(string? raw)
    {
        var url = MailText.Clean(raw, MailText.MaxUrl);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.IdnHost))
        {
            return new MailLinkDisplay(MailText.Clean(uri.IdnHost, MailText.MaxDomain), url, isWebLink: true);
        }

        return new MailLinkDisplay("unknown host", url, isWebLink: false);
    }
}
