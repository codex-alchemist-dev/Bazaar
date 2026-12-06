using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Cloudflare;

namespace Bazaar.Server.Mail.Cloudflare.Tests;

public sealed class HttpsSenderTimeoutTests
{
    private sealed class StalledHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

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

    [Fact]
    public async Task A_stalled_sending_api_is_cut_off_by_the_send_timeout_and_nothing_is_recorded()
    {
        var ledger = new Ledger();
        using var http = new HttpClient(new StalledHandler());
        var backend = new HttpsSenderBackend(
            "example.org", http, new Uri("https://api.example.org/"), new Credentials(), ledger, new Encoder(), "footer",
            sendTimeout: TimeSpan.FromMilliseconds(200));
        var mail = new OutboundMail("k-timeout", new MailboxRef("example.org", "agent"), ["to@example.net"], "Hi", "Body");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => backend.SendAsync(mail, TestContext.Current.CancellationToken));

        Assert.Null(ledger.Find("k-timeout"));
    }
}
