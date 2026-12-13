using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Linux;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Linux.Tests;

// Doc 100 section 2 and doc 27 "Connection and sync": the status bar's connection chip.
public sealed class LinuxConnectionFeedTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_open_wire_is_live()
    {
        Assert.Equal((ConnectionState.Live, (TimeSpan?)null), LinuxConnectionFeed.StateOf(true, null, _t0, true, _t0));
    }

    [Fact]
    public void Before_the_first_welcome_and_during_a_quick_retry_it_is_connecting()
    {
        Assert.Equal(ConnectionState.Connecting, LinuxConnectionFeed.StateOf(false, null, _t0, false, _t0.AddSeconds(3)).State);
        Assert.Equal(ConnectionState.Connecting, LinuxConnectionFeed.StateOf(false, null, _t0, true, _t0.AddSeconds(5)).State);
    }

    [Fact]
    public void A_lost_connection_past_the_grace_is_offline_with_the_age_of_the_last_live_moment()
    {
        var reading = LinuxConnectionFeed.StateOf(false, null, _t0, true, _t0.AddMinutes(5));

        Assert.Equal(ConnectionState.Offline, reading.State);
        Assert.Equal(TimeSpan.FromMinutes(5), reading.CacheAge);
    }

    [Fact]
    public void A_wire_that_never_connected_is_offline_without_a_cache_age()
    {
        Assert.Equal((ConnectionState.Offline, (TimeSpan?)null), LinuxConnectionFeed.StateOf(false, null, _t0, false, _t0.AddMinutes(1)));
    }

    [Fact]
    public void No_shared_protocol_version_means_update_required()
    {
        Assert.Equal(ConnectionState.UpdateRequired, LinuxConnectionFeed.StateOf(false, WireClientStopReason.UpgradeRequired, _t0, true, _t0).State);
    }
}
