using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion.Avalonia;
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

    [AvaloniaFact]
    public async Task Below_the_narrow_width_the_detail_replaces_the_list_and_escape_returns()
    {
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 600);
        await Until(() => model.Versions.Count == 6);
        var row = Find<Button>(window, $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}")!;
        Assert.True(row.IsEffectivelyVisible);
        Assert.False(view.ShowsDetail);

        row.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Until(() => Find<TextBox>(window, "File-SKILL.md") is not null);
        Dispatcher.UIThread.RunJobs();

        // The list is rebuilt when the model changes, so the row is looked up again.
        Assert.True(view.ShowsDetail);
        Assert.False(Find<Button>(window, $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}")!.IsEffectivelyVisible);
        Assert.True(Find<TextBlock>(window, "SelectedName")!.IsEffectivelyVisible);

        Find<TextBox>(window, "File-SKILL.md")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.False(view.ShowsDetail);
        Assert.True(Find<Button>(window, $"SkillRow-retry-policy-{port.Digest("retry-policy")[..12]}")!.IsEffectivelyVisible);
        Assert.False(view.ShowList());
        window.Close();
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
        Assert.False(view.ShowsDetail);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_list_is_a_selectable_that_loads_the_selected_version_and_opens_it()
    {
        var port = Realistic();
        var model = new SkillsViewModel(port);
        var view = (SkillsPaneView)SkillsPaneView.Create(Pane(model));
        var window = Show(view, 600);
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
        Assert.False(view.ShowsDetail);

        view.Selection.Activate();
        Assert.True(view.ShowsDetail);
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
