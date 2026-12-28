using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.MemoryInbox.Tests;

/// <summary>
/// The revamped Memory inbox pane (doc 08 section 7.7, doc 100 section 4, doc 101 section 1.1): list rows with the status as a word in a
/// state pill, the selected item's facts and diff on theme tokens, the empty state with its purpose line, and frames in the real bundled
/// themes (PNGs only when <c>BAZAAR_SCREENSHOT_DIR</c> is set).
/// </summary>
public sealed class MemoryInboxPaneLayoutTests
{
    private static MemoryInboxPaneViewModel Pane(MemoryInboxViewModel? model) =>
        new(new PaneDescriptor(PaneKinds.MemoryInbox, "Memory inbox", "", System.Text.Json.JsonElement.Parse("{}")), model);

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    private static Window Show(Control content, double width, double height = 900)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // Five held candidates across the statuses, ops and kinds a real dreaming run leaves, the newest first.
    private static (FakeInboxPort Port, InboxItemInfo Retry) Realistic()
    {
        var port = new FakeInboxPort();
        var now = DateTimeOffset.UtcNow;
        InboxItemInfo Add(string title, string op, string kind, string path, string status, bool tainted, string reason, TimeSpan age, string text, string? current, string? note = null)
        {
            var item = new InboxItemInfo(Guid.NewGuid(), FakeInboxPort.FakeAgent, op, kind, path, title, status, tainted, reason, now - age, note is null ? null : "owner", note);
            port.Items.Add(item);
            port.Texts[item.Id] = (text, current);
            return item;
        }

        var retry = Add(
            "Retry policy for flaky calls", "rewrite", "patch", "agents/ada/memory/semantic/retry-policy.md", "pending", true,
            "Two notes disagree on how many tries to make; the newer episode says five.", TimeSpan.FromMinutes(12),
            "# Retry policy\n\nUse exponential backoff with full jitter.\nStart at 200 ms, double each try.\nGive up after five tries and say so in the chat.\n",
            "# Retry policy\n\nUse exponential backoff with full jitter.\nStart at 200 ms, double each try.\nGive up after three tries.\n");
        Add("Missed the standup", "create", "failure_lesson", "agents/ada/memory/failures/missed-standup.md", "pending", false,
            "From the episode of Tuesday morning.", TimeSpan.FromHours(3), "# Missed the standup\n\nSet a reminder before rest.\n", null);
        Add("Standup habit", "rewrite", "patch", "agents/ada/memory/semantic/standup-habit.md", "promoted", false,
            "Tightens the habit note.", TimeSpan.FromDays(1), "# Standup habit\n\nPost before 9.\n", "# Standup habit\n\nPost early.\n", "T2");
        Add("Old deploy checklist", "deprecate", "patch", "agents/ada/memory/semantic/deploy-checklist.md", "rejected", false,
            "Superseded by the release notes skill.", TimeSpan.FromDays(3), "# Old deploy checklist\n", "# Old deploy checklist\n\nStep one.\n");
        Add("Vault link to the style guide", "rewrite", "patch", "agents/ada/memory/semantic/style.md", "stale", false,
            "Repairs a broken link.", TimeSpan.FromDays(9), "# Style\n\nSee [[house-style]].\n", "# Style\n\nSee [[style-guide]].\n", "expired");
        return (port, retry);
    }

    private static IEnumerable<string?> RowWords(Control root) =>
        root.GetVisualDescendants().OfType<ListRow>().SelectMany(r => r.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text);

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task Frames_show_every_status_as_a_word_and_the_selected_item_with_its_diff(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var (port, retry) = Realistic();
        var model = new MemoryInboxViewModel(port, new OneAgent());
        var window = Show(MemoryInboxPaneView.Create(Pane(model)), 1200);
        await Until(() => model.Items.Count == 2 && model.Agents.Count == 1);
        await model.SetStatusFilterAsync("all");
        await Until(() => model.Items.Count == 5);
        await model.SelectAsync(model.Items.Single(i => i.Id == retry.Id));
        await Until(() => Find<TextBox>(window, "ProposedText") is not null);

        // Each row is a shared list row whose state is a word beside its colour, never a raw code or colour alone.
        Assert.Equal(5, window.GetVisualDescendants().OfType<ListRow>().Count());
        var words = RowWords(window).ToList();
        Assert.Contains("Pending", words);
        Assert.Contains("Promoted", words);
        Assert.Contains("Rejected", words);
        Assert.Contains("Stale", words);
        Assert.DoesNotContain(words, w => w is "pending" or "promoted" or "rejected" or "stale");
        Assert.DoesNotContain(words, w => w?.Contains(" · ", StringComparison.Ordinal) == true);
        Assert.Contains("New failure lesson for Ada", words);
        Assert.Contains("12 min", words);
        Assert.True(window.GetVisualDescendants().OfType<ListRow>().Single(r => r.TitleText.Text == retry.Title).IsSelected);

        // The detail: title, the state pill's word, the facts in their own places, the untrusted label and the diff on health pairs.
        Assert.Equal(retry.Title, Find<TextBlock>(window, "SelectedTitle")!.Text);
        Assert.Equal("Pending", Find<TextBlock>(window, "SelectedStatus")!.Text);
        Assert.Equal("Ada", Find<Grid>(window, "SelectedFacts")!.Children.OfType<TextBlock>().ElementAt(1).Text);
        Assert.StartsWith("Capped at T1", Find<TextBlock>(window, "SelectedTaint")!.Text, StringComparison.Ordinal);
        Assert.Contains("untrusted", Find<TextBlock>(window, "UntrustedLabel")!.Text, StringComparison.Ordinal);
        Assert.Equal(theme.Colour("color.accent.default"), ((ISolidColorBrush)Find<Button>(window, "PromoteT2Button")!.Resources["ButtonBackground"]!).Color);
        var diff = Find<StackPanel>(window, "DiffView")!;
        var added = diff.Children.OfType<Grid>().Single(g => ((TextBlock)((Border)g.Children[0]).Child!).Text == "+");
        Assert.Equal(theme.Colour("color.health.healthy.background"), ((ISolidColorBrush)((Border)added.Children[0]).Background!).Color);
        var removed = diff.Children.OfType<Grid>().Single(g => ((TextBlock)((Border)g.Children[0]).Child!).Text == "-");
        Assert.Equal(theme.Colour("color.health.failing.background"), ((ISolidColorBrush)((Border)removed.Children[0]).Background!).Color);

        Frames.Save(window, "memory-inbox-" + themeName);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task Frames_of_an_empty_inbox_show_the_purpose_line_and_what_fills_it(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var model = new MemoryInboxViewModel(new FakeInboxPort(), new OneAgent());
        var window = Show(MemoryInboxPaneView.Create(Pane(model)), 1200);
        await Until(() => model.ListNotice.Length > 0);

        var notice = Find<TextBlock>(window, "ListNotice")!;
        Assert.StartsWith("Nothing is waiting for you.", notice.Text, StringComparison.Ordinal);
        Assert.Equal(theme.Colour("color.text.secondary"), ((ISolidColorBrush)notice.Foreground!).Color);
        Assert.Equal("0", Find<TextBlock>(window, "InboxCount")!.Text);
        Assert.Empty(window.GetVisualDescendants().OfType<ListRow>());
        Assert.NotNull(Find<TextBlock>(window, "DetailHint"));
        Assert.Equal("Pending", Find<ComboBox>(window, "StatusFilter")!.SelectedItem);

        Frames.Save(window, "memory-inbox-empty-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public async Task At_760_wide_the_detail_sits_below_the_list()
    {
        using var theme = new BundledTheme("void");
        var (port, retry) = Realistic();
        var model = new MemoryInboxViewModel(port, new OneAgent());
        var window = Show(MemoryInboxPaneView.Create(Pane(model)), 760);
        await Until(() => model.Items.Count == 2);
        await model.SelectAsync(model.Items.Single(i => i.Id == retry.Id));
        await Until(() => Find<TextBox>(window, "ProposedText") is not null);

        var list = window.GetVisualDescendants().OfType<ListRow>().First().TranslatePoint(default, window)!.Value;
        var title = Find<TextBlock>(window, "SelectedTitle")!.TranslatePoint(default, window)!.Value;
        Assert.True(title.Y > list.Y);
        Frames.Save(window, "memory-inbox-760-void");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_erase_preview_warns_in_a_well_and_confirm_is_a_quiet_danger_button()
    {
        using var theme = new BundledTheme("void");
        var model = new MemoryInboxViewModel(new FakeInboxPort(), new OneAgent());
        var window = Show(MemoryInboxPaneView.Create(Pane(model)), 1200);
        await Until(() => model.Agents.Count == 1);
        model.OpenErase();
        model.SetEraseAgent(FakeInboxPort.FakeAgent);
        model.SetEraseMode(EraseMode.All);
        model.PreviewErase();
        await Until(() => Find<Button>(window, "EraseConfirmButton") is not null);

        var confirm = Find<Button>(window, "EraseConfirmButton")!;
        Assert.Contains("danger", confirm.Classes);
        Assert.False(confirm.IsEnabled);
        Assert.Contains("git history", Find<TextBlock>(window, "ErasePreviewText")!.Text, StringComparison.Ordinal);
        Frames.Save(window, "memory-inbox-erase-void");
        window.Close();
    }

    [Theory]
    [InlineData("pending", "Pending", PillState.Degraded)]
    [InlineData("promoted", "Promoted", PillState.Healthy)]
    [InlineData("rejected", "Rejected", PillState.Unobserved)]
    [InlineData("stale", "Stale", PillState.Unobserved)]
    public void Each_status_has_a_word_and_a_state_colour(string status, string word, PillState state)
    {
        Assert.Equal(word, MemoryInboxPaneView.StatusWord(status));
        Assert.Equal(state, MemoryInboxPaneView.PillFor(status));
    }

    [Theory]
    [InlineData("promoted", "T2", "Promoted to T2")]
    [InlineData("stale", "expired", "Expired before anyone decided it")]
    [InlineData("rejected", "T3", "Rejected: T3")]
    [InlineData("rejected", null, "Rejected")]
    [InlineData("stale", "base moved or text unusable", "Stale: base moved or text unusable")]
    public void A_decision_reads_from_its_status_first(string status, string? note, string words)
    {
        var item = new InboxItemInfo(Guid.NewGuid(), FakeInboxPort.FakeAgent, "rewrite", "patch", "agents/a/memory/x.md", "X", status, false, "", DateTimeOffset.UtcNow, "owner", note);

        Assert.Equal(words, MemoryInboxPaneView.DecisionWords(item));
    }

    [AvaloniaFact]
    public async Task Model_text_stays_under_the_untrusted_label_when_the_item_cannot_be_fetched()
    {
        using var theme = new BundledTheme("void");
        var port = new FakeInboxPort();
        var gone = port.Add("Vanished note");
        var model = new MemoryInboxViewModel(port, new OneAgent());
        var window = Show(MemoryInboxPaneView.Create(Pane(model)), 1200);
        await Until(() => model.Items.Count == 1);
        port.Items.Clear();
        await model.SelectAsync(gone);
        await Until(() => model.DetailNotice.Length > 0 && Find<TextBlock>(window, "DetailNotice") is not null);

        Assert.Null(model.Detail);
        Assert.Equal(MemoryInboxPaneView.UntrustedFallbackText, Find<TextBlock>(window, "UntrustedLabel")!.Text);
        Assert.NotNull(Find<TextBlock>(window, "SelectedReason"));
        window.Close();
    }

    private sealed class OneAgent : Bazaar.Client.Org.IOrgSnapshotSource
    {
        public Task<Bazaar.Client.Org.OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new Bazaar.Client.Org.OrgSnapshot([], [new Bazaar.Client.Org.OrgAgentSummary(FakeInboxPort.FakeAgent, "Ada")], []));
    }
}
