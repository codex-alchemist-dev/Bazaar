using System.Globalization;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

public sealed class GcListViewModelTests
{
    private static readonly Guid _dm = Guid.Parse("0196a6f0-0000-7000-8000-000000000201");
    private static readonly Guid _group = Guid.Parse("0196a6f0-0000-7000-8000-000000000202");
    private static readonly DateTimeOffset _ts = DateTimeOffset.Parse("2026-11-18T12:00:00+00:00", CultureInfo.InvariantCulture);

    private static GcListReply Reply() => new(
        [new GcListItem(_dm, string.Empty, "dm", 2, 10, null), new GcListItem(_group, "general", "general", 3, 42, _ts)],
        false,
        _group);

    [Fact]
    public async Task Rows_come_from_gc_list_over_the_wire_with_dm_group_and_unread()
    {
        var cursors = new InMemoryCursorStore();
        cursors.Save(new StreamCursor(WireStreams.Gc(_group), 40, 0));
        var requester = new FakeGcListRequester(Reply());
        var list = new GcListViewModel(_ => null, gc => GcListViewModel.LastReadFrom(cursors, gc));

        await list.LoadAsync(ct => new GcListSource(requester).ListAsync(cancellationToken: ct), action => action(), TestContext.Current.CancellationToken);

        Assert.Equal("gc.list", requester.Type);
        Assert.Equal(2, list.Items.Count);
        Assert.True(list.Items[0].IsDirectMessage);
        Assert.Equal("DM", list.Items[0].KindBadge);
        Assert.Null(list.Items[0].UnreadCount);
        Assert.Equal("group", list.Items[1].KindBadge);
        Assert.Equal(2, list.Items[1].UnreadCount);
        Assert.True(list.Items[1].IsDefault);
        Assert.Equal(string.Empty, list.Status);
    }

    [Fact]
    public void An_empty_answer_says_so()
    {
        var list = new GcListViewModel(_ => null, _ => null);

        list.Apply(new GcListReply([], false, null));

        Assert.Empty(list.Items);
        Assert.Equal(GcListViewModel.StatusEmpty, list.Status);
    }

    [Fact]
    public async Task A_failed_fetch_shows_the_failure_and_keeps_no_rows()
    {
        var list = new GcListViewModel(_ => null, _ => null);

        await list.LoadAsync(_ => Task.FromException<GcListReply>(new InvalidOperationException("down")), action => action(), TestContext.Current.CancellationToken);

        Assert.Empty(list.Items);
        Assert.Equal(GcListViewModel.StatusFailed, list.Status);
    }

    [Fact]
    public void Choosing_a_row_opens_that_chat_and_raises_the_change()
    {
        var opened = new List<Guid>();
        var list = new GcListViewModel(gc => { opened.Add(gc); return new FakeChatViewModel(); }, _ => null);
        var changes = 0;
        list.ChatChanged += (_, _) => changes++;

        Assert.True(list.Choose(_group));

        Assert.Equal([_group], opened);
        Assert.NotNull(list.CurrentChat);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A_chat_that_cannot_open_leaves_the_list_showing_and_says_so()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        list.Apply(Reply());

        Assert.False(list.Choose(_dm));

        Assert.Null(list.CurrentChat);
        Assert.Equal(GcListViewModel.StatusOpenFailed, list.Status);
    }

    [Fact]
    public void The_last_read_cursor_is_only_known_after_the_client_applied_an_entry()
    {
        var cursors = new InMemoryCursorStore();

        Assert.Null(GcListViewModel.LastReadFrom(cursors, _group));

        cursors.Save(new StreamCursor(WireStreams.Gc(_group), 7, 0));
        Assert.Equal(7, GcListViewModel.LastReadFrom(cursors, _group));
    }

    [Fact]
    public void Signed_out_is_not_claimed_while_a_chat_is_already_running()
    {
        var running = new GcListViewModel(_ => null, _ => null, new FakeChatViewModel());
        var idle = new GcListViewModel(_ => null, _ => null);

        running.ShowSignedOut();
        idle.ShowSignedOut();

        Assert.Equal(string.Empty, running.Status);
        Assert.Equal(GcListViewModel.StatusSignedOut, idle.Status);
    }

    [Fact]
    public void OpenInitial_opens_the_default_chat_else_the_first_only_when_none_runs()
    {
        var a = Guid.Parse("0196a6f0-0000-7000-8000-000000000501");
        var b = Guid.Parse("0196a6f0-0000-7000-8000-000000000502");
        var ts = DateTimeOffset.Parse("2026-11-18T12:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture);
        var items = new[] { new GcListItem(a, "a", "a", 2, 1, ts), new GcListItem(b, "b", "b", 2, 1, ts) };
        var opened = new List<Guid>();
        var list = new GcListViewModel(g => { opened.Add(g); return new FakeChatViewModel(); }, _ => null);

        Assert.False(list.OpenInitial());
        list.Apply(new GcListReply(items, false, b));
        Assert.True(list.OpenInitial());
        Assert.Equal([b], opened);
        Assert.False(list.OpenInitial());

        var first = new GcListViewModel(g => { opened.Add(g); return new FakeChatViewModel(); }, _ => null);
        first.Apply(new GcListReply(items, false, null));
        Assert.True(first.OpenInitial());
        Assert.Equal(a, opened[^1]);

        var running = new GcListViewModel(_ => null, _ => null, new FakeChatViewModel());
        running.Apply(new GcListReply(items, false, null));
        Assert.False(running.OpenInitial());
    }
}
