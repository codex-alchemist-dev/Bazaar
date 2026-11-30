using System.Globalization;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

public sealed class GcListItemViewModelTests
{
    private static readonly Guid _dm = Guid.Parse("0196a6f0-0000-7000-8000-000000000101");
    private static readonly Guid _group = Guid.Parse("0196a6f0-0000-7000-8000-000000000102");
    private static readonly DateTimeOffset _ts = DateTimeOffset.Parse("2026-11-18T12:00:00+00:00", CultureInfo.InvariantCulture);

    [Fact]
    public void A_two_member_dm_reads_as_a_DM_and_any_other_kind_as_a_group()
    {
        var dm = GcListItemViewModel.From(new GcListItem(_dm, string.Empty, "dm", 2, 10, null), null, null);
        var group = GcListItemViewModel.From(new GcListItem(_group, "general", "general", 3, 42, _ts), null, null);

        Assert.True(dm.IsDirectMessage);
        Assert.Equal("DM", dm.KindBadge);
        Assert.Equal("Direct message", dm.Title);
        Assert.False(group.IsDirectMessage);
        Assert.Equal("group", group.KindBadge);
        Assert.Equal("general", group.Title);
        Assert.Equal(_ts, group.LastActivity);
    }

    [Fact]
    public void Unread_is_the_head_sequence_past_the_last_read_cursor()
    {
        var item = new GcListItem(_group, "general", "general", 3, 42, _ts);

        Assert.Equal(2, GcListItemViewModel.From(item, null, 40).UnreadCount);
        Assert.Equal(0, GcListItemViewModel.From(item, null, 42).UnreadCount);
        Assert.Equal(0, GcListItemViewModel.From(item, null, 50).UnreadCount);
    }

    [Fact]
    public void Without_a_cursor_the_unread_count_is_unknown_not_zero()
    {
        var item = new GcListItem(_group, "general", "general", 3, 42, _ts);

        Assert.Null(GcListItemViewModel.From(item, null, null).UnreadCount);
    }

    [Fact]
    public void The_server_default_gc_is_marked()
    {
        var item = new GcListItem(_group, "general", "general", 3, 42, _ts);

        Assert.True(GcListItemViewModel.From(item, _group, null).IsDefault);
        Assert.False(GcListItemViewModel.From(item, _dm, null).IsDefault);
    }
}
