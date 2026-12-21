using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Org;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Skills.Tests;

/// <summary>
/// The revamped Skills pane (doc 100 section 4, doc 101 section 1.1): list plus detail, the narrow switch, the empty state, the list as
/// a panes-region selectable, and frames in the real bundled themes (PNGs only when <c>BAZAAR_SCREENSHOT_DIR</c> is set).
/// </summary>
public sealed class SkillsPaneLayoutTests
{
    private const string _retryText = "# Retry policy\n\nUse exponential backoff with full jitter for flaky network calls.\nStart at 200 ms, double each try, cap at 30 s.\nGive up after 6 tries and say so in the chat: name the call, the last error and what to check.\n";

    private static SkillsPaneViewModel Pane(SkillsViewModel? model) =>
        new(new PaneDescriptor(PaneKinds.Skills, "Skills", "", System.Text.Json.JsonElement.Parse("{}")), model);

    private static T? Find<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    private static string Hex(char c) => new(c, 64);

    // Six skills across the four states, and one Vault folder not registered yet.
    private static FakeSkillsPort Realistic()
    {
        var port = new FakeSkillsPort();
        var retry = port.AddFolder("retry-policy", _retryText);
        port.AddFolder("incident-triage", "# Incident triage\n");
        port.Versions.AddRange(
        [
            new SkillVersionInfo("luau-lint", Hex('a'), SkillVersionState.Quarantined, "external", "Runs the headless Luau checks and explains each warning in plain words.", 3_210, null),
            new SkillVersionInfo("vault-gardener", Hex('b'), SkillVersionState.Quarantined, "agent", "Finds orphaned notes and suggests wiki-links between them.", 1_874, null),
            new SkillVersionInfo("retry-policy", retry, SkillVersionState.Reviewed, "external", "Picks backoff and retry limits for flaky network calls.", _retryText.Length, null),
            new SkillVersionInfo("code-review", Hex('c'), SkillVersionState.Approved, "owner", "Reviews a pull request against the house checklist before a person looks.", 6_402, "owner-device-7f3a91"),
            new SkillVersionInfo("release-notes", Hex('d'), SkillVersionState.Approved, "agent", "Drafts release notes from the pull requests merged since the last tag.", 2_048, "owner-device-7f3a91"),
            new SkillVersionInfo("standup-digest", Hex('e'), SkillVersionState.Revoked, "owner", "Summarises yesterday's chat into a three-line standup.", 912, null),
        ]);
        return port;
    }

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

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Frames_show_six_skills_and_the_selected_one_with_its_files(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 1000);
        await Until(() => model.Versions.Count == 6);
        await model.SelectAsync(model.Versions[2]);
        await Until(() => Find<TextBox>(window, "File-SKILL.md") is not null);

        Assert.Equal("Reviewed", Find<TextBlock>(window, "SelectedState")!.Text);
        Frames.Save(window, "skills-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_empty_state_says_how_to_add_a_skill()
    {
        using var theme = new BundledTheme("void");
        var window = Show(SkillsPaneView.Create(Pane(new SkillsViewModel(new FakeSkillsPort()))), 1000);

        var notice = Find<TextBlock>(window, "ListNotice")!;
        Assert.StartsWith("No skills yet.", notice.Text, StringComparison.Ordinal);
        Assert.Null(Find<Border>(window, "SkillsLayout"));
        Frames.Save(window, "skills-empty-void");
        window.Close();
    }

    // Realistic, plus an approved version whose files are in the Vault, and two agents from the org snapshot; Ada already holds it.
    private static (FakeSkillsPort Port, SkillsViewModel Model) WithGrants()
    {
        var port = Realistic();
        const string review = "# Code review\n\nCheck the house list before a person looks: tests with every change, no secrets, plain copy.\n";
        var digest = port.AddFolder("code-review", review);
        var at = port.Versions.FindIndex(v => v.Name == "code-review");
        port.Versions[at] = port.Versions[at] with { Digest = digest, SizeBytes = review.Length };
        port.Grants["agent-ada"] = ["code-review"];
        return (port, new SkillsViewModel(port, org: new TwoAgents()));
    }

    private sealed class TwoAgents : IOrgSnapshotSource
    {
        public Task<OrgSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new OrgSnapshot([], [new OrgAgentSummary("agent-ada", "Ada"), new OrgAgentSummary("agent-charles", "Charles")], []));
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task Frames_at_760_wide_show_the_list_with_the_opened_version_below_it(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var (port, model) = WithGrants();
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 760);
        await Until(() => model.Versions.Count == 6 && model.Agents.Count == 2);
        Assert.True(view.IsNarrow);
        Frames.Save(window, "skills-760-list-" + themeName);

        Find<Button>(window, $"SkillRow-code-review-{port.Digest("code-review")[..12]}")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<TextBox>(window, "File-SKILL.md") is not null);
        Settle(window);

        Assert.True(Find<ScrollViewer>(window, "SkillsColumn")!.Offset.Y > 0);
        Frames.Save(window, "skills-760-opened-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Below_820_pixels_the_detail_sits_below_the_list_and_scrolls_into_view_when_a_row_opens()
    {
        // Doc 99 section 3.8 "Layout": "Below 820 pixels (the pane beside the chat): one column, the detail below the list, scrolled into
        // view on selection."
        Assert.Equal(820, SkillsPaneView.NarrowWidth);
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 819, 600);
        await Until(() => model.Versions.Count == 6);
        var column = Find<ScrollViewer>(window, "SkillsColumn")!;
        string RowName() => $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}";

        Assert.True(view.IsNarrow);
        Assert.Equal(0, column.Offset.Y);
        Assert.True(Find<TextBlock>(window, "DetailHint")!.IsEffectivelyVisible);

        Find<Button>(window, RowName())!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<TextBox>(window, "File-SKILL.md") is not null);
        Settle(window);

        // Nothing is hidden: the list stays above the detail in the one column, and the column scrolled down to the detail.
        var row = Find<Button>(window, RowName())!;
        var name = Find<TextBlock>(window, "SelectedName")!;
        Assert.True(row.IsEffectivelyVisible);
        Assert.True(name.IsEffectivelyVisible);
        var grid = (Visual)column.Content!;
        Assert.True(row.TranslatePoint(default, grid)!.Value.Y < name.TranslatePoint(default, grid)!.Value.Y);
        Assert.True(column.Offset.Y > 0);
        var nameInView = name.TranslatePoint(default, column)!.Value.Y;
        Assert.InRange(nameInView, 0, column.Viewport.Height / 2);
        window.Close();
    }

    [AvaloniaFact]
    public async Task At_820_pixels_and_wider_the_list_and_the_detail_sit_side_by_side_and_nothing_scrolls_the_pane()
    {
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 820, 600);
        await Until(() => model.Versions.Count == 6);

        Assert.False(view.IsNarrow);
        Find<Button>(window, $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<TextBox>(window, "File-SKILL.md") is not null);
        Settle(window);

        var column = Find<ScrollViewer>(window, "SkillsColumn")!;
        Assert.Equal(0, column.Offset.Y);
        var grid = (Visual)column.Content!;
        var row = Find<Button>(window, $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}")!.TranslatePoint(default, grid)!.Value;
        var name = Find<TextBlock>(window, "SelectedName")!.TranslatePoint(default, grid)!.Value;
        Assert.True(name.X > row.X);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Each_row_shows_name_description_digest_source_trust_and_size()
    {
        // Doc 99 section 3.8 "List": "each with name, short digest, source trust (shown as its taint: owner, external = hard taint,
        // agent = soft taint), size and description."
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var window = Show(SkillsPaneView.Create(Pane(model)), 1000);
        await Until(() => model.Versions.Count == 6);

        var rows = window.GetVisualDescendants().OfType<ListRow>().ToDictionary(r => r.TitleText.Text!);
        string[] Texts(ListRow row) => [.. row.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty)];
        Assert.Equal(["luau-lint", "Runs the headless Luau checks and explains each warning in plain words.", "aaaaaaa", "Hard taint", "3.1 KB"], Texts(rows["luau-lint"]));
        Assert.Equal(["vault-gardener", "Finds orphaned notes and suggests wiki-links between them.", "bbbbbbb", "Soft taint", "1.8 KB"], Texts(rows["vault-gardener"]));
        Assert.Equal("Owner", Texts(rows["code-review"])[3]);
        Assert.Equal("912 B", Texts(rows["standup-digest"])[4]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Grants_are_a_grant_or_remove_toggle_that_sends_put_or_delete()
    {
        using var theme = new BundledTheme("void");
        var (port, model) = WithGrants();
        var window = Show(SkillsPaneView.Create(Pane(model)), 1000);
        await Until(() => model.Versions.Count == 6 && model.Agents.Count == 2);
        await model.SelectAsync(model.Versions.Single(v => v.Name == "code-review"));
        Dispatcher.UIThread.RunJobs();

        var ada = Find<Button>(window, "Grant-agent-ada")!;
        var charles = Find<Button>(window, "Grant-agent-charles")!;
        Assert.Equal("Remove", ada.Content);
        Assert.Equal("Grant", charles.Content);
        Assert.Empty(window.GetVisualDescendants().OfType<CheckBox>());
        Frames.Save(window, "skills-grants-void");

        charles.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<Button>(window, "Grant-agent-charles") is { Content: "Remove" });
        Find<Button>(window, "Grant-agent-ada")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<Button>(window, "Grant-agent-ada") is { Content: "Grant" });

        Assert.Equal(["grant code-review agent-charles", "ungrant code-review agent-ada"], port.Calls.Where(c => c.Contains("grant", StringComparison.Ordinal)));
        window.Close();
    }

    // Lets the pane lay out and run what the layout queued, including the scroll owed to an opened row.
    private static void Settle(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaFact]
    public async Task At_full_width_the_list_and_the_detail_show_side_by_side()
    {
        var model = new SkillsViewModel(Realistic());
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 1000);
        await Until(() => model.Versions.Count == 6);

        Assert.True(Find<TextBlock>(window, "DetailHint")!.IsEffectivelyVisible);
        Assert.True(Find<StackPanel>(window, "StateHeading-quarantined")!.IsEffectivelyVisible);
        view.Selection.Activate();
        Assert.False(view.IsNarrow);
        Assert.Equal(0, Find<ScrollViewer>(window, "SkillsColumn")!.Offset.Y);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_list_is_a_selectable_that_loads_the_selected_version_and_opens_it()
    {
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 600, 500);
        await Until(() => model.Versions.Count == 6);
        var changes = 0;
        view.Selection.Changed += (_, _) => changes++;

        Assert.Equal(6, view.Selection.Count);
        Assert.Equal(-1, view.Selection.Selected);

        // The shell's panes region finds the list through ISelectableHost, with no head-specific registration.
        Assert.Same(view.Selection, new PaneSelectable(window).Current);

        // The list runs quarantined, reviewed, approved, revoked: the third row is retry-policy.
        view.Selection.Select(2);
        await Until(() => model.SelectedFiles is not null);
        Assert.Equal("retry-policy", model.Selected!.Name);
        Assert.Equal(2, view.Selection.Selected);
        Assert.True(changes > 0);
        Assert.Contains("files retry-policy", port.Calls);
        var column = Find<ScrollViewer>(window, "SkillsColumn")!;
        Settle(window);
        Assert.Equal(0, column.Offset.Y);

        // Enter opens the selected version: in the one-column layout the detail below the list scrolls into view.
        view.Selection.Activate();
        Settle(window);
        Assert.True(column.Offset.Y > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.Selection.Select(6));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Rows_follow_the_selection_and_copy_has_no_joined_meta_strings()
    {
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var window = Show(SkillsPaneView.Create(Pane(model)), 1000);
        await Until(() => model.Versions.Count == 6);
        await model.SelectAsync(model.Versions[3]);
        Dispatcher.UIThread.RunJobs();

        var rows = window.GetVisualDescendants().OfType<ListRow>().ToList();
        Assert.Equal(6, rows.Count);
        Assert.Equal(["code-review"], rows.Where(r => r.IsSelected).Select(r => r.TitleText.Text));
        Assert.Equal("Approved", Find<TextBlock>(window, "SelectedState")!.Text);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").Contains(" · ", StringComparison.Ordinal));
        window.Close();
    }
}
