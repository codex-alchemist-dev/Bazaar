namespace Bazaar.Server.Mail.BuiltIn.Tests;

public class GatedMailSubmissionSinkTests
{
    private static readonly OutboundMail _mail = new("k", new MailboxRef("bazaar.test", "alice"), ["bob@example.org"], "s", "t");

    private sealed class Inner : IMailSubmissionSink
    {
        public int Calls { get; private set; }

        public Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(MailHandOverResult.Accepted);
        }
    }

    private sealed class Gate(Func<bool> open) : IMailSendGate
    {
        public ValueTask<bool> MaySendAsync(CancellationToken ct) => ValueTask.FromResult(open());
    }

    private sealed class ThrowingGate : IMailSendGate
    {
        public ValueTask<bool> MaySendAsync(CancellationToken ct) => throw new InvalidOperationException("down");
    }

    [Fact]
    public async Task A_closed_gate_answers_temporary_and_nothing_reaches_the_inner_sink_then_it_passes_when_open()
    {
        var open = false;
        var inner = new Inner();
        var sink = new GatedMailSubmissionSink(inner, [new Gate(() => open)]);

        var held = await sink.SubmitAsync(_mail, TestContext.Current.CancellationToken);
        Assert.Equal(MailHandOverOutcome.TemporaryFailure, held.Outcome);
        Assert.Equal(0, inner.Calls);

        open = true;
        var sent = await sink.SubmitAsync(_mail, TestContext.Current.CancellationToken);
        Assert.Equal(MailHandOverOutcome.Accepted, sent.Outcome);
        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task A_gate_that_throws_holds_the_submission()
    {
        var inner = new Inner();
        var sink = new GatedMailSubmissionSink(inner, [new ThrowingGate()]);

        var result = await sink.SubmitAsync(_mail, TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
        Assert.Equal(0, inner.Calls);
    }

    [Fact]
    public async Task A_send_ledger_hold_from_the_inner_path_is_a_temporary_failure_not_an_error()
    {
        var sink = new GatedMailSubmissionSink(new HeldInner(), []);

        var result = await sink.SubmitAsync(_mail, TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.TemporaryFailure, result.Outcome);
    }

    [Fact]
    public async Task With_no_gate_the_inner_sink_is_called()
    {
        var inner = new Inner();
        var result = await new GatedMailSubmissionSink(inner, []).SubmitAsync(_mail, TestContext.Current.CancellationToken);

        Assert.Equal(MailHandOverOutcome.Accepted, result.Outcome);
        Assert.Equal(1, inner.Calls);
    }

    private sealed class HeldInner : IMailSubmissionSink
    {
        public Task<MailHandOverResult> SubmitAsync(OutboundMail mail, CancellationToken ct) => throw new MailSendHeldException();
    }
}
