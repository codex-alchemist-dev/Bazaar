using Bazaar.Contracts.Approvals;

namespace Bazaar.Client.Approvals.Tests;

public class PlatformSeamsTests
{
    [Theory]
    [InlineData(5, BiometricOutcome.Cancelled)]
    [InlineData(10, BiometricOutcome.Cancelled)]
    [InlineData(13, BiometricOutcome.Cancelled)]
    [InlineData(1, BiometricOutcome.Unavailable)]
    [InlineData(11, BiometricOutcome.Unavailable)]
    [InlineData(12, BiometricOutcome.Unavailable)]
    [InlineData(14, BiometricOutcome.Unavailable)]
    [InlineData(7, BiometricOutcome.Failed)]
    [InlineData(9, BiometricOutcome.Failed)]
    [InlineData(3, BiometricOutcome.Failed)]
    [InlineData(-1, BiometricOutcome.Failed)]
    [InlineData(9999, BiometricOutcome.Failed)]
    public void An_error_code_is_never_a_success(int code, BiometricOutcome expected)
    {
        var outcome = BiometricErrorMap.FromErrorCode(code);

        Assert.Equal(expected, outcome);
        Assert.NotEqual(BiometricOutcome.Succeeded, outcome);
    }
}

public class SingleUseAuthorizationTests
{
    private sealed class Op;

    private static (SingleUseAuthorization<Op> Slot, FakeTime Clock) Make()
    {
        var clock = new FakeTime();
        return (new SingleUseAuthorization<Op>(clock, TimeSpan.FromSeconds(30)), clock);
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Nothing_is_held_without_a_prompt()
    {
        var (slot, _) = Make();

        Assert.Null(slot.Take());
    }

    [Fact]
    public void An_offered_operation_is_taken_once()
    {
        var (slot, _) = Make();
        var op = new Op();
        slot.Offer(op);

        Assert.Same(op, slot.Take());
        Assert.Null(slot.Take());
    }

    [Fact]
    public void An_expired_operation_is_refused()
    {
        var (slot, clock) = Make();
        slot.Offer(new Op());
        clock.Now += TimeSpan.FromSeconds(31);

        Assert.Null(slot.Take());
    }

    [Fact]
    public void Clear_drops_a_held_operation()
    {
        var (slot, _) = Make();
        slot.Offer(new Op());
        slot.Clear();

        Assert.Null(slot.Take());
    }

    [Fact]
    public void A_new_offer_replaces_the_old_one()
    {
        var (slot, _) = Make();
        var second = new Op();
        slot.Offer(new Op());
        slot.Offer(second);

        Assert.Same(second, slot.Take());
        Assert.Null(slot.Take());
    }
}
