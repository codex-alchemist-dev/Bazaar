using Bazaar.Http.RateLimiting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Http.RateLimiting.Tests;

public sealed class HttpRateLimiterTests
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-7000-8000-0000000000b2");

    [Fact]
    public void A_burst_passes_then_the_bucket_refills_with_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero));
        var limiter = new HttpRateLimiter(new HttpRateLimitOptions { RequestBurst = 2, RequestsPerSecond = 1 }, clock);

        Assert.True(limiter.TryAcquire(_alice, out _));
        Assert.True(limiter.TryAcquire(_alice, out _));
        Assert.False(limiter.TryAcquire(_alice, out var wait));
        Assert.True(wait >= 1);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(limiter.TryAcquire(_alice, out _));
    }

    [Fact]
    public void Each_principal_has_its_own_bucket()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 29, 0, 0, 0, TimeSpan.Zero));
        var limiter = new HttpRateLimiter(new HttpRateLimitOptions { RequestBurst = 1, RequestsPerSecond = 1 }, clock);

        Assert.True(limiter.TryAcquire(_alice, out _));
        Assert.False(limiter.TryAcquire(_alice, out _));
        Assert.True(limiter.TryAcquire(_bob, out _));
    }

    [Fact]
    public void The_validator_rejects_non_positive_rates()
    {
        var validator = new HttpRateLimitOptionsValidator();
        Assert.True(validator.Validate(null, new HttpRateLimitOptions()).Succeeded);
        Assert.True(validator.Validate(null, new HttpRateLimitOptions { RequestsPerSecond = 0 }).Failed);
        Assert.True(validator.Validate(null, new HttpRateLimitOptions { RequestBurst = 0 }).Failed);
    }
}
