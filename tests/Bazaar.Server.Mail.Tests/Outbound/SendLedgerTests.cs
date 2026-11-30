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

    [Fact]
    public async Task Racing_sends_with_one_key_send_exactly_once()
    {
        var ledger = new SendLedger();
        var sends = 0;
        var gate = new TaskCompletionSource();

        async Task<SendReceipt> SendAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref sends);
            await gate.Task;
            return new SendReceipt("k-race", "<one@example.org>", AlreadySent: false);
        }

        var calls = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => ledger.SendOnceAsync("k-race", SendAsync, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken))
            .ToArray();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        gate.SetResult();
        var receipts = await Task.WhenAll(calls);

        Assert.Equal(1, sends);
        Assert.All(receipts, r => Assert.Equal("<one@example.org>", r.BackendMessageId));
        Assert.Equal(1, receipts.Count(r => !r.AlreadySent));
    }

    [Fact]
    public async Task A_key_with_a_receipt_is_not_sent_again()
    {
        var ledger = new SendLedger();
        var sends = 0;
        Task<SendReceipt> SendAsync(CancellationToken ct)
        {
            sends++;
            return Task.FromResult(new SendReceipt("k-1", "<a@example.org>", AlreadySent: false));
        }

        var first = await ledger.SendOnceAsync("k-1", SendAsync, TestContext.Current.CancellationToken);
        var second = await ledger.SendOnceAsync("k-1", SendAsync, TestContext.Current.CancellationToken);

        Assert.Equal(1, sends);
        Assert.False(first.AlreadySent);
        Assert.True(second.AlreadySent);
    }

    [Fact]
    public async Task A_failed_send_records_nothing_so_a_retry_may_send()
    {
        var ledger = new SendLedger();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ledger.SendOnceAsync("k-fail", _ => throw new InvalidOperationException("down"), TestContext.Current.CancellationToken));
        Assert.Null(ledger.Find("k-fail"));

        var receipt = await ledger.SendOnceAsync(
            "k-fail", _ => Task.FromResult(new SendReceipt("k-fail", "<b@example.org>", AlreadySent: false)), TestContext.Current.CancellationToken);
        Assert.False(receipt.AlreadySent);
    }

    [Fact]
    public async Task Different_keys_send_independently()
    {
        var ledger = new SendLedger();
        var sends = 0;
        Task<SendReceipt> SendAsync(string key) { Interlocked.Increment(ref sends); return Task.FromResult(new SendReceipt(key, $"<{key}@example.org>", AlreadySent: false)); }

        await Task.WhenAll(
            ledger.SendOnceAsync("a", _ => SendAsync("a"), TestContext.Current.CancellationToken),
            ledger.SendOnceAsync("b", _ => SendAsync("b"), TestContext.Current.CancellationToken));

        Assert.Equal(2, sends);
    }

    private sealed class Gate(Func<bool> open) : IMailSendGate
    {
        public ValueTask<bool> MaySendAsync(CancellationToken ct) => ValueTask.FromResult(open());
    }

    [Fact]
    public async Task A_closed_gate_holds_a_new_send_records_nothing_and_a_retry_sends_once_it_opens()
    {
        var open = false;
        var sends = 0;
        var ledger = new SendLedger([new Gate(() => open)]);
        Task<SendReceipt> Send(CancellationToken _) => Task.FromResult(new SendReceipt("k-1", "<id@example.org>", AlreadySent: false)).ContinueWith(t => { sends++; return t.Result; }, TaskScheduler.Default);

        await Assert.ThrowsAsync<MailSendHeldException>(() => ledger.SendOnceAsync("k-1", Send, TestContext.Current.CancellationToken));
        Assert.Equal(0, sends);
        Assert.Null(ledger.Find("k-1"));

        open = true;
        var receipt = await ledger.SendOnceAsync("k-1", Send, TestContext.Current.CancellationToken);
        Assert.Equal(1, sends);
        Assert.False(receipt.AlreadySent);
    }

    [Fact]
    public async Task A_key_that_already_has_a_receipt_still_returns_it_while_the_gate_is_closed()
    {
        var open = true;
        var ledger = new SendLedger([new Gate(() => open)]);
        await ledger.SendOnceAsync("k-2", _ => Task.FromResult(new SendReceipt("k-2", "<a@example.org>", AlreadySent: false)), TestContext.Current.CancellationToken);

        open = false;
        var again = await ledger.SendOnceAsync("k-2", _ => throw new InvalidOperationException("must not send"), TestContext.Current.CancellationToken);

        Assert.True(again.AlreadySent);
    }
}
