namespace Bazaar.Client.Shell.Tests;

public sealed class StatusBarModelTests
{
    [Fact]
    public void Starts_in_normal_mode_connecting_with_the_default_hints()
    {
        var model = new StatusBarModel();

        Assert.Equal("Normal", model.Mode);
        Assert.Equal(ConnectionState.Connecting, model.Connection);
        Assert.Equal("Connecting", model.ConnectionLabel);
        Assert.Same(StatusBarModel.DefaultHints, model.Hints);
        Assert.Equal(["Space", ":", "?"], model.Hints.Select(hint => hint.Keys));
    }

    [Fact]
    public void Setting_a_property_raises_change_once_and_not_for_the_same_value()
    {
        var model = new StatusBarModel();
        var raised = new List<string?>();
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        model.Pending = "3g";
        model.Pending = "3g";

        Assert.Equal([nameof(StatusBarModel.Pending)], raised);
    }

    [Theory]
    [InlineData(ConnectionState.Live, null, "Live")]
    [InlineData(ConnectionState.Offline, null, "Offline")]
    [InlineData(ConnectionState.Offline, 300, "Offline, cache 5 min old")]
    [InlineData(ConnectionState.Offline, 30, "Offline, cache under a minute old")]
    [InlineData(ConnectionState.Offline, 7200, "Offline, cache 2 h old")]
    [InlineData(ConnectionState.UpdateRequired, null, "Update required")]
    public void Connection_label_reads_in_words(ConnectionState state, int? ageSeconds, string expected)
    {
        var model = new StatusBarModel
        {
            Connection = state,
            CacheAge = ageSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
        };

        Assert.Equal(expected, model.ConnectionLabel);
    }

    [Fact]
    public void Connection_and_cache_age_also_announce_the_label()
    {
        var model = new StatusBarModel();
        var raised = new List<string?>();
        model.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        model.Connection = ConnectionState.Offline;
        model.CacheAge = TimeSpan.FromMinutes(3);

        Assert.Equal(
            [nameof(StatusBarModel.Connection), nameof(StatusBarModel.ConnectionLabel), nameof(StatusBarModel.CacheAge), nameof(StatusBarModel.ConnectionLabel)],
            raised);
    }

    [Fact]
    public void Clear_transient_resets_one_key_sequence_but_keeps_mode_region_and_connection()
    {
        var model = new StatusBarModel
        {
            Mode = "Command",
            Pending = "3g",
            Overlay = "Move to: Workday",
            Notice = "No handler for kanban",
            Hints = [new KeyHint("t", "next tab")],
            Region = "Rail",
            Connection = ConnectionState.Live,
        };

        model.ClearTransient();

        Assert.Equal(string.Empty, model.Pending);
        Assert.Equal(string.Empty, model.Overlay);
        Assert.Equal(string.Empty, model.Notice);
        Assert.Same(StatusBarModel.DefaultHints, model.Hints);
        Assert.Equal("Command", model.Mode);
        Assert.Equal("Rail", model.Region);
        Assert.Equal(ConnectionState.Live, model.Connection);
    }

    [Fact]
    public void Null_text_becomes_empty_and_null_hints_restore_the_defaults()
    {
        var model = new StatusBarModel { Mode = null!, Hints = null! };

        Assert.Equal(string.Empty, model.Mode);
        Assert.Same(StatusBarModel.DefaultHints, model.Hints);
    }

    [Theory]
    [InlineData(59, "under a minute")]
    [InlineData(60, "1 min")]
    [InlineData(3599, "59 min")]
    [InlineData(3600, "1 h")]
    [InlineData(86_400, "1 day")]
    [InlineData(3 * 86_400, "3 days")]
    public void Age_is_in_words(int seconds, string expected) =>
        Assert.Equal(expected, StatusBarModel.Age(TimeSpan.FromSeconds(seconds)));

    // The age a feed keeps is the shown one: the same words give the same value, so the feed can skip a write that changes nothing.
    [Theory]
    [InlineData(-30, 0)]
    [InlineData(59, 0)]
    [InlineData(61, 60)]
    [InlineData(3599, 3540)]
    [InlineData(3600 + 1799, 3600)]
    [InlineData(86_399, 23 * 3600)]
    [InlineData(86_400 + 7200, 86_400)]
    [InlineData(3 * 86_400 + 5, 3 * 86_400)]
    public void Shown_age_is_cut_to_the_unit_the_words_use(int seconds, int shownSeconds)
    {
        var shown = StatusBarModel.ShownAge(TimeSpan.FromSeconds(seconds));

        Assert.Equal(TimeSpan.FromSeconds(shownSeconds), shown);
        Assert.Equal(StatusBarModel.Age(TimeSpan.FromSeconds(Math.Max(0, seconds))), StatusBarModel.Age(shown));
    }
}
