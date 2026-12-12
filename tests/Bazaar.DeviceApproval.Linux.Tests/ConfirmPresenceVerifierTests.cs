using Bazaar.DeviceApproval;
using Bazaar.DeviceApproval.Linux;

namespace Bazaar.DeviceApproval.Linux.Tests;

public sealed class ConfirmPresenceVerifierTests
{
    private sealed class Confirm(Func<CancellationToken, ValueTask<ConfirmChoice>> answer) : IApprovalConfirmation
    {
        public int Asked { get; private set; }

        public string? Reason { get; private set; }

        public ValueTask<ConfirmChoice> ConfirmAsync(string reason, CancellationToken cancellationToken)
        {
            Asked++;
            Reason = reason;
            return answer(cancellationToken);
        }
    }

    [Theory]
    [InlineData(ConfirmChoice.Approved, PresenceOutcome.Verified)]
    [InlineData(ConfirmChoice.Cancelled, PresenceOutcome.Cancelled)]
    [InlineData(ConfirmChoice.Unavailable, PresenceOutcome.Unavailable)]
    public async Task Each_choice_maps_to_one_outcome(ConfirmChoice choice, PresenceOutcome expected)
    {
        var confirm = new Confirm(_ => ValueTask.FromResult(choice));
        var verifier = new ConfirmPresenceVerifier(confirm);

        Assert.Equal(expected, await verifier.VerifyAsync("Approve merge [abcd1234]", TestContext.Current.CancellationToken));
        Assert.Equal("Approve merge [abcd1234]", confirm.Reason);
    }

    [Fact]
    public async Task It_asks_afresh_every_time()
    {
        var confirm = new Confirm(_ => ValueTask.FromResult(ConfirmChoice.Approved));
        var verifier = new ConfirmPresenceVerifier(confirm);

        await verifier.VerifyAsync("a", TestContext.Current.CancellationToken);
        await verifier.VerifyAsync("a", TestContext.Current.CancellationToken);

        Assert.Equal(2, confirm.Asked);
    }

    [Fact]
    public async Task No_answer_in_time_is_cancelled_and_signs_nothing()
    {
        var confirm = new Confirm(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ConfirmChoice.Approved;
        });
        var verifier = new ConfirmPresenceVerifier(confirm, TimeSpan.FromMilliseconds(50));

        Assert.Equal(PresenceOutcome.Cancelled, await verifier.VerifyAsync("a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_callers_own_cancellation_still_throws()
    {
        var confirm = new Confirm(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ConfirmChoice.Approved;
        });
        var verifier = new ConfirmPresenceVerifier(confirm);
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await verifier.VerifyAsync("a", source.Token));
    }

    [Fact]
    public async Task A_linux_software_key_never_reaches_the_prompt()
    {
        // The shared gate refuses a software custody before it asks, so the person is not prompted for nothing.
        var confirm = new Confirm(_ => ValueTask.FromResult(ConfirmChoice.Approved));
        var gate = new ApprovalGate(new SoftSigner(), new ConfirmPresenceVerifier(confirm));

        var refusal = await Assert.ThrowsAsync<ApprovalRefusedException>(async () => await gate.ApproveAsync(new byte[] { 1 }, "r", TestContext.Current.CancellationToken));

        Assert.Equal(ApprovalRefusal.SoftwareKey, refusal.Reason);
        Assert.Equal(0, confirm.Asked);
    }

    private sealed class SoftSigner : IApprovalSigner
    {
        public ApprovalKeyCustody Custody => ApprovalKeyCustody.Software;

        public ValueTask<ApprovalSignature> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
