using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Resilience.Tests;

public sealed class ResilienceBreakerTests
{
    private static HttpResilienceProfile Profile(int throughput = 4) => new()
    {
        BreakerFailureRatio = 0.5,
        BreakerMinimumThroughput = throughput,
        BreakerSamplingDuration = TimeSpan.FromSeconds(30),
        BreakerBreakDuration = TimeSpan.FromSeconds(10),
    };

    private static string? Call(ResilienceBreaker breaker, HttpResilienceProfile profile, bool ok)
    {
        Assert.True(breaker.TryAcquire(profile, out var probe));
        return breaker.Record(profile, ok, probe);
    }

    [Fact]
    public void Opens_on_the_ratio_once_the_minimum_throughput_ran_and_reports_when_it_lets_go()
    {
        var time = new FakeTimeProvider();
        var breaker = new ResilienceBreaker(time);
        var profile = Profile();

        Assert.Null(Call(breaker, profile, ok: false));
        Assert.Null(Call(breaker, profile, ok: false));
        Assert.Null(Call(breaker, profile, ok: false));
        Assert.Equal("Open", Call(breaker, profile, ok: false));

        Assert.Equal("Open", breaker.State);
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(10), breaker.OpenUntil);
        Assert.False(breaker.TryAcquire(profile, out _));
    }

    [Fact]
    public void One_probe_after_the_break_decides_and_only_one_call_is_let_through()
    {
        var time = new FakeTimeProvider();
        var breaker = new ResilienceBreaker(time);
        var profile = Profile();
        for (var i = 0; i < 4; i++)
        {
            Call(breaker, profile, ok: false);
        }

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(breaker.TryAcquire(profile, out var probe));
        Assert.True(probe);
        Assert.False(breaker.TryAcquire(profile, out _));

        Assert.Equal("Closed", breaker.Record(profile, ok: true, probe));
        Assert.Equal("Closed", breaker.State);
        Assert.Null(breaker.OpenUntil);
    }

    [Fact]
    public void A_failed_probe_opens_the_breaker_again()
    {
        var time = new FakeTimeProvider();
        var breaker = new ResilienceBreaker(time);
        var profile = Profile();
        for (var i = 0; i < 4; i++)
        {
            Call(breaker, profile, ok: false);
        }

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(breaker.TryAcquire(profile, out var probe));

        Assert.Equal("Open", breaker.Record(profile, ok: false, probe));
        Assert.Equal("Open", breaker.State);
    }

    [Fact]
    public void A_zero_break_duration_turns_the_breaker_off()
    {
        var breaker = new ResilienceBreaker(new FakeTimeProvider());
        var profile = Profile();
        profile.BreakerBreakDuration = TimeSpan.Zero;

        for (var i = 0; i < 20; i++)
        {
            Assert.Null(Call(breaker, profile, ok: false));
        }

        Assert.Equal("Closed", breaker.State);
    }

    [Fact]
    public void A_changed_profile_takes_effect_with_a_fresh_closed_breaker()
    {
        var time = new FakeTimeProvider();
        var breaker = new ResilienceBreaker(time);
        for (var i = 0; i < 4; i++)
        {
            Call(breaker, Profile(), ok: false);
        }

        Assert.Equal("Open", breaker.State);
        Assert.True(breaker.TryAcquire(Profile(throughput: 8), out _));
    }
}
