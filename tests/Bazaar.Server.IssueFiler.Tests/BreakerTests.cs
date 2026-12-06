namespace Bazaar.Server.IssueFiler.Tests;

public class BreakerTests
{
    [Fact]
    public void Ten_failures_in_five_minutes_open_the_sink_for_fifteen_and_then_it_closes()
    {
        var clock = new Clock();
        var breaker = new SinkBreaker(clock);

        for (var i = 0; i < 9; i++)
        {
            Assert.False(breaker.RecordFailure("s"));
        }

        Assert.False(breaker.IsOpen("s"));
        Assert.True(breaker.RecordFailure("s"));
        Assert.True(breaker.IsOpen("s"));
        Assert.False(breaker.IsOpen("other"));

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.True(breaker.IsOpen("s"));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(breaker.IsOpen("s"));
    }

    [Fact]
    public void Failures_spread_past_the_window_do_not_open_it_and_reset_closes_it()
    {
        var clock = new Clock();
        var breaker = new SinkBreaker(clock);

        for (var i = 0; i < 20; i++)
        {
            breaker.RecordFailure("s");
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.False(breaker.IsOpen("s"));

        for (var i = 0; i < 10; i++)
        {
            breaker.RecordFailure("s");
        }

        Assert.True(breaker.IsOpen("s"));
        breaker.Reset("s");
        Assert.False(breaker.IsOpen("s"));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
