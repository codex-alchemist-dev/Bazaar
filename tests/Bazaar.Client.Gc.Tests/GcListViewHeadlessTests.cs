using System.Globalization;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

public sealed class GcListViewHeadlessTests
{
    private static readonly Guid _dm = Guid.Parse("0196a6f0-0000-7000-8000-000000000401");
    private static readonly Guid _group = Guid.Parse("0196a6f0-0000-7000-8000-000000000402");
    private static readonly DateTimeOffset _ts = DateTimeOffset.Parse("2026-11-18T12:00:00+00:00", CultureInfo.InvariantCulture);

    private static GcListViewModel ListWith(Func<Guid, IChatViewModel?> open, long? lastRead)
    {
        var list = new GcListViewModel(open, _ => lastRead);
        list.Apply(new GcListReply(
            [new GcListItem(_dm, string.Empty, "dm", 2, 42, _ts), new GcListItem(_group, "general", "general", 3, 42, _ts)],
            false,
            _group));
        return list;
    }

    [AvaloniaFact]
    public void The_list_shows_one_row_per_gc_with_its_kind_and_unread_count()
    {
        var list = ListWith(_ => null, lastRead: 40);
        var view = new GcListView(list);
        var window = new Window { Content = view };
        window.Show();

        var listBox = view.GetLogicalDescendants().OfType<ListBox>().Single();
        listBox.ApplyTemplate();
        listBox.Measure(new Size(400, 600));
        listBox.Arrange(new Rect(0, 0, 400, 600));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var texts = list.Items.SelectMany(item => GcListView.Row(item).GetLogicalDescendants().OfType<TextBlock>()).Select(t => t.Text ?? string.Empty).ToList();

        Assert.Equal(2, listBox.ItemCount);
        Assert.Contains("DM", texts);
        Assert.Contains("group", texts);
        Assert.Contains(texts, t => t.Contains("2 unread", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void Choosing_a_row_opens_that_gc()
    {
        var opened = new List<Guid>();
        var list = ListWith(gc => { opened.Add(gc); return new FakeChatViewModel(); }, lastRead: null);
        var view = new GcListView(list);
        var window = new Window { Content = view };
        window.Show();

        var listBox = view.GetLogicalDescendants().OfType<ListBox>().Single();
        listBox.SelectedIndex = 1;

        Assert.Equal([_group], opened);
        Assert.NotNull(list.CurrentChat);
        window.Close();
    }

    [AvaloniaFact]
    public void The_status_line_follows_the_model()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var view = new GcListView(list);
        var window = new Window { Content = view };
        window.Show();

        list.ShowStatus(GcListViewModel.StatusSignedOut);

        var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
        Assert.Contains(GcListViewModel.StatusSignedOut, texts);
        window.Close();
    }
}
