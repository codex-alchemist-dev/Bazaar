using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class CrashLoopDetectorTests
{
    [Fact]
    public void Five_starts_inside_ten_minutes_trip_it()
    {
        var clock = new FakeTimeProvider();
        var detector = new CrashLoopDetector(5, TimeSpan.FromMinutes(10), clock);

        for (var i = 0; i < 4; i++)
        {
            Assert.False(detector.RecordStart());
            clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.True(detector.RecordStart());
    }

    [Fact]
    public void Starts_spread_wider_than_the_window_never_trip_it()
    {
        var clock = new FakeTimeProvider();
        var detector = new CrashLoopDetector(5, TimeSpan.FromMinutes(10), clock);

        for (var i = 0; i < 20; i++)
        {
            Assert.False(detector.RecordStart());
            clock.Advance(TimeSpan.FromMinutes(3));
        }
    }
}
