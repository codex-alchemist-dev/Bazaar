using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.ReaderSessions;
using Microsoft.Extensions.Logging;
using BuiltInInboundSink = Bazaar.Server.Mail.BuiltIn.IInboundMailSink;
using PipelineSink = Bazaar.Server.Mail.Inbound.IInboundMailSink;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// The built-in receiver's inbound sink (doc 22 inbound flow, WP4; PROPOSED block "Inbound delivery, submission and mail sealing").
/// It runs the pipeline sink first, so every screen and the quarantine stay in force, then stores clean mail sealed, runs the reader
/// session and tells the agent's inbox GC. The sender is never told what happened to a message: quarantined, dropped, held and
/// delivered mail all answer Accepted. Only a failure to store (or to screen) answers "try later", so mail waits at the sender and
/// is never lost. Nothing here logs or posts a body, a subject or a link.
/// </summary>
public sealed partial class InboundDeliverySink(
    PipelineSink pipeline,
    IMailDeliveryStore store,
    IMailInboxRouter? router,
    IMailTriage? triage,
    IInboxMailPoster? poster,
    ILogger<InboundDeliverySink> logger) : BuiltInInboundSink
{
    private const int _maxMessageIdChars = 998;

    private static readonly string[] _mechanisms = ["spf", "dkim", "dmarc"];

    /// <inheritdoc />
    public async Task<MailHandOverResult> DeliverAsync(RawMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        try
        {
            var result = await pipeline.AcceptAsync(mail, ct).ConfigureAwait(false);
            if (result.Disposition != InboundDisposition.Delivered || result.Parsed is not { } parsed)
            {
                // Quarantined and dropped mail is the pipeline's; the sender learns nothing either way.
                return MailHandOverResult.Accepted;
            }

            var mailbox = await store.FindMailboxAsync(mail.Mailbox, ct).ConfigureAwait(false);
            if (mailbox is null)
            {
                return MailHandOverResult.Rejected;
            }

            var route = router is null ? null : await router.ResolveAsync(mailbox, ct).ConfigureAwait(false);
            var readerPath = route is not null && triage is not null && poster is not null;
            var codes = ScreenCodesOf(parsed);
            var stored = await store.StoreInboundAsync(
                new InboundMailToStore(
                    mailbox.Id,
                    MessageKeyOf(parsed, mail.Bytes.Span),
                    parsed.FromAddress,
                    codes,
                    AuthenticationJsonOf(parsed),
                    mail.Bytes,
                    mail.ReceivedAt,
                    readerPath ? StoredMailState.Held : StoredMailState.Received),
                ct).ConfigureAwait(false);

            if (stored.Duplicate || !readerPath)
            {
                return MailHandOverResult.Accepted;
            }

            await ReadAndAnnounceAsync(route!, stored.MessageId, parsed, mail.ReceivedAt, codes, ct).ConfigureAwait(false);
            return MailHandOverResult.Accepted;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.DeliveryFailed(ex);
            return MailHandOverResult.Temporary;
        }
    }

    /// <summary>
    /// The reader step. Any failure leaves the stored message held (fail soft: unread mail is never delivered) and still answers Accepted,
    /// because the message is safely stored.
    /// </summary>
    private async Task ReadAndAnnounceAsync(MailInboxRoute route, Guid messageId, ParsedMail parsed, DateTimeOffset receivedAt, IReadOnlyList<string> codes, CancellationToken ct)
    {
        try
        {
            var handover = await triage!.TriageAsync(route.AgentId, messageId, parsed, ct).ConfigureAwait(false);
            if (handover is not HandoverIntakeResult.Stored { Status: HandoverStatus.Accepted })
            {
                logger.HeldAfterReader(messageId);
                return;
            }

            var eventId = await poster!.PostAsync(new InboxMailNotice(route, messageId, SenderDomainOf(parsed.FromAddress), receivedAt, codes), ct).ConfigureAwait(false);
            await store.SetStateAsync(messageId, StoredMailState.Delivered, eventId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.ReaderStepFailed(ex, messageId);
        }
    }

    /// <summary>The dedupe key within a mailbox: the Message-ID, or a digest of the bytes when there is none or it is too long to store.</summary>
    internal static string MessageKeyOf(ParsedMail parsed, ReadOnlySpan<byte> raw)
    {
        var id = parsed.MessageId?.Trim();
        return string.IsNullOrEmpty(id) || id.Length > _maxMessageIdChars
            ? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(raw))
            : id;
    }

    /// <summary>The authentication results as words (<c>spf=pass</c>). Anything but a letters-only result reads as none.</summary>
    internal static IReadOnlyList<string> ScreenCodesOf(ParsedMail parsed)
    {
        var codes = new List<string>(_mechanisms.Length);
        foreach (var mechanism in _mechanisms)
        {
            codes.Add(mechanism + "=" + AuthResultOf(parsed, mechanism));
        }

        return codes;
    }

    internal static string AuthenticationJsonOf(ParsedMail parsed)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            foreach (var mechanism in _mechanisms)
            {
                json.WriteString(mechanism, AuthResultOf(parsed, mechanism));
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string AuthResultOf(ParsedMail parsed, string mechanism)
    {
        foreach (var (_, value) in parsed.AuthenticationResults)
        {
            var match = AuthResultPattern(mechanism).Match(value);
            if (match.Success)
            {
                return match.Groups["r"].Value.ToLowerInvariant();
            }
        }

        return "none";
    }

    /// <summary>The sender's domain, lower-cased, or null when the header has no usable address.</summary>
    internal static string? SenderDomainOf(string? from)
    {
        if (string.IsNullOrWhiteSpace(from))
        {
            return null;
        }

        var text = from.Trim();
        var open = text.LastIndexOf('<');
        var close = text.LastIndexOf('>');
        if (open >= 0 && close > open)
        {
            text = text[(open + 1)..close];
        }

        var at = text.LastIndexOf('@');
        if (at < 0 || at == text.Length - 1)
        {
            return null;
        }

        var domain = text[(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
        return DomainPattern().IsMatch(domain) ? domain : null;
    }

    private static Regex AuthResultPattern(string mechanism) =>
        new(@"\b" + mechanism + @"\s*=\s*(?<r>[a-z]{2,12})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$", RegexOptions.CultureInvariant, 200)]
    private static partial Regex DomainPattern();
}
