using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Shell.Tests;

/// <summary>The status bar's connection chip follows the head's connection (doc 100 section 2; doc 27 "Connection and sync").</summary>
public class ConnectionChipFeedTests
{
    private sealed class FakeConnection
    {
        public ConnectionReading Reading { get; set; }
    }

    private static (StatusBarModel Model, FakeConnection Connection, FakeTimeProvider Time, ConnectionChipFeed Feed) Start()
    {
        var model = new StatusBarModel();
        var connection = new FakeConnection();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 9, 0, 0, TimeSpan.Zero));
        var feed = new ConnectionChipFeed(model, () => connection.Reading, time, action => action());
        feed.Start();
        return (model, connection, time, feed);
    }

    [Fact]
    public void A_connection_moving_through_its_states_moves_the_chip_label()
    {
        var (model, connection, time, feed) = Start();
        using var _ = feed;
        Assert.Equal("Connecting", model.ConnectionLabel);

        connection.Reading = new ConnectionReading(Connected: true);
        time.Advance(ConnectionChipFeed.PollInterval);
        Assert.Equal(ConnectionState.Live, model.Connection);
        Assert.Equal("Live", model.ConnectionLabel);

        // The socket drops: a quick retry reads as Connecting; past the grace what the head shows is as old as the last live moment,
        // and the age moves on while it stays down.
        connection.Reading = new ConnectionReading(Connected: false);
        time.Advance(ConnectionChipFeed.PollInterval);
        Assert.Equal("Connecting", model.ConnectionLabel);
        time.Advance(ConnectionChipFeed.RetryGrace);
        Assert.Equal("Offline, cache under a minute old", model.ConnectionLabel);
        time.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal("Offline, cache 3 min old", model.ConnectionLabel);

        connection.Reading = new ConnectionReading(Connected: true);
        time.Advance(ConnectionChipFeed.PollInterval);
        Assert.Equal("Live", model.ConnectionLabel);
        Assert.Null(model.CacheAge);

        // The server refuses this build with 4426: the connection stops for good and the chip says so.
        connection.Reading = new ConnectionReading(Connected: false, UpdateRequired: true, Stopped: true);
        time.Advance(ConnectionChipFeed.PollInterval);
        Assert.Equal("Update required", model.ConnectionLabel);
    }

    [Fact]
    public void A_connection_that_stops_before_it_was_ever_live_is_offline_with_no_age()
    {
        var (model, connection, time, feed) = Start();
        using var _ = feed;

        connection.Reading = new ConnectionReading(Connected: false, Stopped: true);
        time.Advance(ConnectionChipFeed.PollInterval);

        Assert.Equal(ConnectionState.Offline, model.Connection);
        Assert.Equal("Offline", model.ConnectionLabel);
    }

    [Fact]
    public void A_server_that_never_answers_reads_as_offline_with_no_age_once_the_grace_passes()
    {
        var (model, _, time, feed) = Start();
        using var _ = feed;

        time.Advance(ConnectionChipFeed.RetryGrace);

        Assert.Equal("Offline", model.ConnectionLabel);
        Assert.Null(model.CacheAge);
    }

    [Fact]
    public void The_feed_writes_only_when_the_chip_changes_so_a_steady_connection_leaves_the_model_alone()
    {
        var (model, connection, time, feed) = Start();
        using var _ = feed;
        connection.Reading = new ConnectionReading(Connected: true);
        time.Advance(ConnectionChipFeed.PollInterval);
        var changes = 0;
        model.PropertyChanged += (_, _) => changes++;

        time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(0, changes);
    }

    [Fact]
    public void A_long_outage_changes_the_chip_only_when_its_text_changes()
    {
        var (model, connection, time, feed) = Start();
        using var _ = feed;
        connection.Reading = new ConnectionReading(Connected: true);
        time.Advance(ConnectionChipFeed.PollInterval);
        connection.Reading = new ConnectionReading(Connected: false);
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal("Offline, cache 1 h old", model.ConnectionLabel);
        var labels = new List<string>();
        model.PropertyChanged += (_, change) =>
        {
            // Every write the feed makes changes what the chip says.
            if (change.PropertyName == nameof(StatusBarModel.ConnectionLabel)) labels.Add(model.ConnectionLabel);
        };

        // Read every second for 59 minutes, then every minute for 23 hours more: the text moves at 2 h, then each hour, then at one day.
        for (var second = 0; second < 59 * 60; second++) time.Advance(ConnectionChipFeed.PollInterval);
        Assert.Empty(labels);
        for (var minute = 0; minute < 23 * 60; minute++) time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal([.. Enumerable.Range(2, 22).Select(h => $"Offline, cache {h} h old"), "Offline, cache 1 day old"], labels);
    }

    [Fact]
    public void A_disposed_feed_stops_reading()
    {
        var (model, connection, time, feed) = Start();
        feed.Dispose();

        connection.Reading = new ConnectionReading(Connected: true);
        time.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal("Connecting", model.ConnectionLabel);
    }

    [Theory]
    [InlineData(true, false, false, ConnectionState.Live)]
    [InlineData(false, true, true, ConnectionState.UpdateRequired)]
    [InlineData(true, true, false, ConnectionState.UpdateRequired)]
    [InlineData(false, false, false, ConnectionState.Connecting)]
    [InlineData(false, false, true, ConnectionState.Offline)]
    public void Map_gives_the_state_of_a_reading_at_the_start(bool connected, bool updateRequired, bool stopped, ConnectionState expected)
    {
        var (state, age) = ConnectionChipFeed.Map(new ConnectionReading(connected, updateRequired, stopped), null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        Assert.Equal(expected, state);
        Assert.Null(age);
    }

    [Theory]
    [InlineData(9, false, ConnectionState.Connecting, null)]
    [InlineData(10, false, ConnectionState.Offline, 0)]
    [InlineData(5, true, ConnectionState.Offline, 0)]
    [InlineData(185, false, ConnectionState.Offline, 3)]
    [InlineData(300, false, ConnectionState.Offline, 5)]
    [InlineData(2 * 3600 + 185, false, ConnectionState.Offline, 120)]
    [InlineData(-3600, false, ConnectionState.Offline, 0)]
    public void Map_gives_the_state_of_a_lost_connection(int secondsDown, bool stopped, ConnectionState expected, int? ageMinutes)
    {
        DateTimeOffset lastLive = DateTimeOffset.UnixEpoch.AddHours(2);
        var (state, age) = ConnectionChipFeed.Map(
            new ConnectionReading(Connected: false, Stopped: stopped), lastLive, DateTimeOffset.UnixEpoch, lastLive.AddSeconds(secondsDown));

        Assert.Equal(expected, state);
        Assert.Equal(ageMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null, age);
    }
}
