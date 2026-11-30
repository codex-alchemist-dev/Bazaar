using Bazaar.Server.Components.Remote;
using Xunit;

namespace Bazaar.Server.Remote.Tests;

public sealed class RemoteTokenOptionsTests
{
    [Fact]
    public void The_shipped_defaults_validate()
    {
        new RemoteTokenOptions().Validate();
    }

    [Fact]
    public void A_lifetime_at_the_bound_is_accepted_and_one_past_it_is_refused()
    {
        new RemoteTokenOptions
        {
            AccessTokenMinutes = RemoteTokenOptions.MaxAccessTokenMinutes,
            RefreshSlidingDays = RemoteTokenOptions.MaxRefreshDays,
            RefreshAbsoluteDays = RemoteTokenOptions.MaxRefreshDays,
        }.Validate();

        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteTokenOptions { AccessTokenMinutes = RemoteTokenOptions.MaxAccessTokenMinutes + 1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteTokenOptions { RefreshAbsoluteDays = RemoteTokenOptions.MaxRefreshDays + 1 }.Validate());
    }

    [Fact]
    public void An_absurd_lifetime_is_refused_before_it_can_overflow_a_clock()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteTokenOptions { RefreshAbsoluteDays = int.MaxValue }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteTokenOptions { AccessTokenMinutes = int.MaxValue }.Validate());
    }

    [Fact]
    public void The_absolute_lifetime_cannot_be_shorter_than_the_sliding_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteTokenOptions { RefreshSlidingDays = 30, RefreshAbsoluteDays = 29 }.Validate());
    }
}
