using System.Text.Json;
using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Cloudflare;

namespace Bazaar.Server.Mail.Cloudflare.Tests;

public sealed class HttpsSenderBackendTests
{
    private sealed class Credentials : IMailCredentialSource
    {
        public Task<MailCredential> GetAsync(MailboxRef box, CancellationToken ct) => Task.FromResult(new MailCredential("user", "secret"));
    }

    private sealed class Ledger : ISendLedger
    {
        private readonly Dictionary<string, SendReceipt> _receipts = [];

        public SendReceipt? Find(string key) => _receipts.GetValueOrDefault(key);

        public SendReceipt Record(SendReceipt receipt) => _receipts[receipt.IdempotencyKey] = receipt;

        public async Task<SendReceipt> SendOnceAsync(string key, Func<CancellationToken, Task<SendReceipt>> send, CancellationToken ct) =>
            Find(key) ?? Record(await send(ct));
    }

    private sealed class Encoder : IOutboundMimeEncoder
    {
        public EncodedMail Encode(OutboundMail mail, string footer) => new("<id@example.org>", mail.TextBody, ReadOnlyMemory<byte>.Empty);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"r1\"}") };
        }
    }

    [Theory]
    [InlineData("\"mallory@evil.example\" <ada@example.net>", "ada@example.net")]
    [InlineData("Ada <ada@example.net>", "ada@example.net")]
    [InlineData("ada@example.net", "ada@example.net")]
    public async Task The_recipient_list_sent_to_the_api_holds_the_parsed_addresses_only(string recipient, string expected)
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);
        var backend = new HttpsSenderBackend("example.org", http, new Uri("https://api.example.org/"), new Credentials(), new Ledger(), new Encoder(), "footer");
        var mail = new OutboundMail("k-parsed", new MailboxRef("example.org", "agent"), [recipient], "Hi", "Body");

        await backend.SendAsync(mail, TestContext.Current.CancellationToken);

        using var json = JsonDocument.Parse(handler.Body!);
        var sent = json.RootElement.GetProperty("to").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal([expected], sent);
    }

    [Fact]
    public async Task An_unparseable_recipient_is_refused_before_anything_is_sent()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler);
        var backend = new HttpsSenderBackend("example.org", http, new Uri("https://api.example.org/"), new Credentials(), new Ledger(), new Encoder(), "footer");
        var mail = new OutboundMail("k-bad", new MailboxRef("example.org", "agent"), ["not an address"], "Hi", "Body");

        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SendAsync(mail, TestContext.Current.CancellationToken));

        Assert.Null(handler.Body);
    }
}
