using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Mail.Quarantine;

namespace Bazaar.Server.Mail.Inbound;

/// <summary>The default <see cref="IInboundMailSink"/>.</summary>
public sealed partial class InboundMailSink(IMailParser parser, IInboundQuarantineService quarantine) : IInboundMailSink
{
    private static readonly ImmutableHashSet<string> _knownResults = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase, "pass", "fail", "softfail", "neutral", "none", "temperror", "permerror", "policy");

    /// <inheritdoc />
    public async Task<InboundResult> AcceptAsync(RawMail raw, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(raw);

        ParsedMail parsed;
        try
        {
            parsed = parser.Parse(raw.Bytes);
        }
        catch (MailLimitException)
        {
            // Size, depth, part and attachment limits all mean "too big or too complex to read": held as oversize.
            var held = await quarantine.HoldAsync(raw, [QuarantineReason.OversizeMessage], ct).ConfigureAwait(false);
            return new InboundResult(InboundDisposition.Quarantined, held.Decision, held.EntryId, null);
        }

        if (parsed.AutoSubmitted)
        {
            return new InboundResult(InboundDisposition.Dropped, new QuarantineDecision(QuarantineAction.Deliver, []), null, null);
        }

        var headers = HeadersOf(parsed, raw.Bytes.Length);
        var outcome = await quarantine.ScreenAsync(raw, headers, parsed.MessageId, ct).ConfigureAwait(false);
        return outcome.Decision.Action == QuarantineAction.Deliver
            ? new InboundResult(InboundDisposition.Delivered, outcome.Decision, null, parsed)
            : new InboundResult(InboundDisposition.Quarantined, outcome.Decision, outcome.EntryId, null);
    }

    private static InboundHeaders HeadersOf(ParsedMail parsed, long bytes) => new(
        From: parsed.FromAddress,
        SpfResult: ResultOf(parsed, "spf"),
        DkimResult: ResultOf(parsed, "dkim"),
        DmarcResult: ResultOf(parsed, "dmarc"),
        MessageBytes: bytes,
        Attachments: [.. parsed.Attachments.Select(a => new AttachmentInfo(a.FileName ?? string.Empty, a.MediaType))],
        Links: LinksOf(parsed.HtmlBody),
        Subject: parsed.Subject,
        TextBody: parsed.TextBody ?? StripTags(parsed.HtmlBody));

    /// <summary>Reads <c>mechanism=result</c> from the Authentication-Results header. Anything but a known result word reads as none.</summary>
    private static string? ResultOf(ParsedMail parsed, string mechanism)
    {
        foreach (var (_, value) in parsed.AuthenticationResults)
        {
            var match = Regex.Match(value, @"\b" + mechanism + @"\s*=\s*(?<r>[a-z]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (match.Success && _knownResults.Contains(match.Groups["r"].Value))
            {
                return match.Groups["r"].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    private static ImmutableArray<LinkInfo> LinksOf(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return [];
        }

        var links = ImmutableArray.CreateBuilder<LinkInfo>();
        foreach (Match match in AnchorPattern().Matches(html))
        {
            links.Add(new LinkInfo(StripTags(match.Groups["text"].Value) ?? string.Empty, System.Net.WebUtility.HtmlDecode(match.Groups["href"].Value)));
        }

        return links.ToImmutable();
    }

    private static string? StripTags(string? html) =>
        html is null ? null : TagPattern().Replace(html, " ");

    [GeneratedRegex("<a\\s[^>]*?href\\s*=\\s*[\"'](?<href>[^\"']*)[\"'][^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, 200)]
    private static partial Regex AnchorPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.Singleline | RegexOptions.CultureInvariant, 200)]
    private static partial Regex TagPattern();
}
