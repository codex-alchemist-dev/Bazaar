using System.Collections.ObjectModel;
using System.ComponentModel;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Gc;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Linux.Tests;

/// <summary>The GC list as the rail commands read it (doc 100 section 3.5): a row opens by index, topgc finds the newest, unread the first unread.</summary>
public sealed class GcListChatRailTests
{
    private static readonly Guid _a = Guid.Parse("0196a6f0-0000-7000-8000-000000000301");
    private static readonly Guid _b = Guid.Parse("0196a6f0-0000-7000-8000-000000000302");
    private static readonly Guid _c = Guid.Parse("0196a6f0-0000-7000-8000-000000000303");
    private static readonly DateTimeOffset _noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class EmptyChat : IChatViewModel
    {
        public ObservableCollection<ChatLine> Lines { get; } = [];

        public string Draft { get; set; } = string.Empty;

        public string Status => "connected";

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public Task SendDraftAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Refresh()
        {
        }

        public void Dispose()
        {
        }
    }

    private static (GcListViewModel List, List<Guid> Opened) List(Func<Guid, long?> lastRead)
    {
        var opened = new List<Guid>();
        var list = new GcListViewModel(gc => { opened.Add(gc); return new EmptyChat(); }, lastRead);
        list.Apply(new GcListReply(
            [
                new GcListItem(_a, "general", "general", 3, 10, _noon.AddHours(-2)),
                new GcListItem(_b, "release", "general", 3, 20, _noon),
                new GcListItem(_c, "design", "general", 3, 30, null),
            ],
            false,
            null));
        return (list, opened);
    }

    [Fact]
    public void A_row_opens_by_index_and_one_out_of_range_does_not()
    {
        var (list, opened) = List(_ => null);
        var rail = new GcListChatRail(list);

        Assert.Equal(3, rail.Count);
        Assert.True(rail.Open(2));
        Assert.False(rail.Open(3));
        Assert.False(rail.Open(-1));
        Assert.Equal([_c], opened);
    }

    [Fact]
    public void The_newest_chat_is_the_one_with_the_latest_activity_and_unread_is_the_first_past_its_cursor()
    {
        var (list, _) = List(gc => gc == _c ? 25 : gc == _a ? 10 : null);
        var rail = new GcListChatRail(list);

        Assert.Equal(1, rail.MostRecentIndex());
        Assert.Equal(2, rail.FirstUnreadIndex());
    }

    [Fact]
    public void With_no_activity_and_nothing_unread_both_say_none()
    {
        var list = new GcListViewModel(_ => new EmptyChat(), _ => null);
        list.Apply(new GcListReply([new GcListItem(_a, "general", "general", 3, 10, null)], false, null));
        var rail = new GcListChatRail(list);

        Assert.Equal(-1, rail.MostRecentIndex());
        Assert.Equal(-1, rail.FirstUnreadIndex());
    }
}
