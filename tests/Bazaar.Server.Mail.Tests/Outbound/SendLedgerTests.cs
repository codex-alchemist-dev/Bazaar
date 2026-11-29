using Bazaar.Server.Mail;

namespace Bazaar.Server.Mail.Tests.Outbound;

public sealed class SendLedgerTests
{
    [Fact]
    public void Repeated_key_returns_the_first_receipt()
    {
        var ledger = new SendLedger();
        Assert.Null(ledger.Find("k-1"));
        ledger.Record(new SendReceipt("k-1", "<id@example.org>", AlreadySent: false));
        var again = ledger.Find("k-1");
        Assert.NotNull(again);
        Assert.True(again!.AlreadySent);
        Assert.Equal("<id@example.org>", again.BackendMessageId);
    }

    [Fact]
    public void A_later_record_for_the_same_key_keeps_the_original_receipt()
    {
        var ledger = new SendLedger();
        var first = ledger.Record(new SendReceipt("k-1", "first@example.org", AlreadySent: false));
        var second = ledger.Record(new SendReceipt("k-1", "second@example.org", AlreadySent: false));

        Assert.Equal("first@example.org", first.BackendMessageId);
        Assert.Equal("first@example.org", second.BackendMessageId);
    }
}
