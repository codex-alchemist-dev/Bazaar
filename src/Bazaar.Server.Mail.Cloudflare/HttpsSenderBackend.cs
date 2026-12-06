using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.Mail;

namespace Bazaar.Server.Mail.Cloudflare;

/// <summary>
/// Outbound through an HTTPS sending API (Cloudflare Email Routing pairs with one; Resend Free is the reference).
/// Sends an Idempotency-Key header so a retry cannot send twice. Ingress is the queue receiver, not this class.
/// </summary>
public sealed class HttpsSenderBackend(
    string domain,
    HttpClient http,
    Uri apiBase,
    IMailCredentialSource credentials,
    ISendLedger ledger,
    IOutboundMimeEncoder encoder,
    string footer,
    TimeSpan? sendTimeout = null) : IMailBackend
{
    private readonly TimeSpan _sendTimeout = sendTimeout is { } t && t > TimeSpan.Zero ? t : TimeSpan.FromSeconds(60);

    private sealed record ApiSendBody(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] IReadOnlyList<string> To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("text")] string Text,
        [property: JsonPropertyName("message_id")] string MessageId);

    private static List<string> ParseRecipients(IReadOnlyList<string> to)
    {
        var parsed = new List<string>(to.Count);
        foreach (var raw in to)
        {
            try
            {
                parsed.Add(new System.Net.Mail.MailAddress(raw).Address);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("A recipient is not a valid address.");
            }
        }

        return parsed;
    }

    private sealed record ApiSendReply([property: JsonPropertyName("id")] string? Id);

    public Task<IReadOnlyList<RawMail>> ReceiveAsync(MailboxRef box, CancellationToken ct) =>
        // Pull happens in SignedQueueReceiver, driven by the host. Nothing to fetch from the sending API.
        Task.FromResult<IReadOnlyList<RawMail>>([]);

    public async Task<SendReceipt> SendAsync(OutboundMail mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        if (!string.Equals(mail.From.Domain, domain, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Sender domain does not match this back end.");
        }

        return await ledger.SendOnceAsync(mail.Key, token => SendCoreAsync(mail, token), ct);
    }

    private async Task<SendReceipt> SendCoreAsync(OutboundMail mail, CancellationToken ct)
    {
        // One overall deadline covers the login lookup and the request, so a stalled API cannot hold the send forever.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_sendTimeout);
        ct = deadline.Token;

        var encoded = encoder.Encode(mail, footer);
        // The API gets the addresses parsed from each recipient, never the raw strings: a display name can carry another address.
        var body = new ApiSendBody(mail.From.Address, ParseRecipients(mail.To), mail.Subject, encoded.TextBody, encoded.MessageId);

        var login = await credentials.GetAsync(mail.From, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(apiBase, "emails"))
        {
            Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.Password);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", mail.Key);

        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var reply = await response.Content.ReadFromJsonAsync<ApiSendReply>(cancellationToken: ct);

        return new SendReceipt(mail.Key, reply?.Id ?? encoded.MessageId, AlreadySent: false);
    }

    public async Task<BackendHealth> ProbeAsync(CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(apiBase, ct);
            return new BackendHealth(response.IsSuccessStatusCode || (int)response.StatusCode < 500, response.StatusCode.ToString());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new BackendHealth(false, ex.GetType().Name);
        }
    }
}
