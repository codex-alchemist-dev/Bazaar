using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Panes;
using Cdax.Settings;
using static Bazaar.Client.Settings.Tests.SettingsTestSupport;

namespace Bazaar.Client.Settings.Tests;

internal enum MailBackEnd
{
    BuiltIn,
    GenericImap,
    CloudflareRouting,
}

/// <summary>
/// The revamped settings pane (doc 100 section 4, doc 101 section 1.1): sections with headings, rows with the editor on the right, the
/// changed-from-default marker, scope captions, the narrow switch, the section list as a panes-region selectable, and frames in the
/// real bundled themes (PNGs only when <c>BAZAAR_SCREENSHOT_DIR</c> is set).
/// </summary>
public sealed class SettingsPaneLayoutTests
{
    // Three areas as a person sees them: their own client keys (install scope, doc 100 section 3.6), the backup drill, and mail. One
    // value is changed from its default; the backup target is chosen per project and either the owner or an operator may change it.
    private static readonly SettingKey<int> _hintDelay = new("client.hints.delay_ms", 500, SettingScope.Install, SettingRole.Operator, "How long the leader key waits before it lists what comes next.", validate: v => v is < 0 or > 5000 ? "Use 0 to 5000 ms." : null);
    private static readonly SettingKey<bool> _statusBar = new("client.status_bar", true, SettingScope.Install, SettingRole.Operator, "Show the status bar with the mode, pending keys and connection.");
    private static readonly SettingKey<int> _compactWidth = new("client.compact_width_px", 1200, SettingScope.Install, SettingRole.Operator, "Below this window width the shell shows one column at a time.");
    private static readonly SettingKey<int> _backupDays = new("backup.days", 7, SettingScope.Install, SettingRole.Operator, "Days between restore drills.", validate: v => v is < 1 or > 90 ? "Days must be 1 to 90." : null);
    private static readonly SettingKey<string> _backupTarget = new("backup.target", "local-disk", SettingScope.Parse("project"), SettingRole.Owner | SettingRole.Operator, "Where backups are written. Change it to an off-site store before going live.");
    private static readonly SettingKey<MailBackEnd> _mailBackEnd = new("mail.back_end", MailBackEnd.BuiltIn, SettingScope.Install, SettingRole.Operator, "How agents send and receive external email.");
    private static readonly SettingKey<string> _mailDomain = new("mail.domain", "mail.example.org", SettingScope.Install, SettingRole.Owner, "The domain agents send from. Only the owner changes it.");

    private static SettingDefinition[] Realistic => [_hintDelay, _statusBar, _compactWidth, _backupDays, _backupTarget, _mailBackEnd, _mailDomain];

    private static PaneDescriptor Descriptor() => new(PaneKinds.Settings, "Settings", string.Empty, JsonElement.Parse("{}"));

    private static async Task<SettingsPaneViewModel> LoadedAsync(SettingDefinition[]? keys = null, params (SettingDefinition Key, string Json)[] stored)
    {
        var snapshot = new SettingsSnapshot(Operator, [.. (keys ?? Realistic).Select(d => new SettingsEntry(d, stored.FirstOrDefault(s => s.Key == d).Json))]);
        var pane = new SettingsPaneViewModel(Descriptor(), new FakeClient(snapshot));
        await pane.LoadAsync(TestContext.Current.CancellationToken);
        return pane;
    }

    private static Window Show(Control content, double width, double height = 900)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static Border Marker(Control root, string key) =>
        root.GetVisualDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == key)
            .GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains(SettingsPaneView.ChangedMarkerClass));

    private static List<Button> Sections(Control root) =>
        [.. root.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "SectionList").Children.OfType<Button>()];

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public async Task Frames_show_three_sections_with_one_changed_row(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var pane = await LoadedAsync(null, (_hintDelay, "350"));
        var window = Show(SettingsPaneView.Create(pane), 1000);

        Assert.Equal(["Backup section", "Client section", "Mail section"], Sections(window).Select(AutomationProperties.GetName));
        Frames.Save(window, "settings-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Not_connected_is_a_whole_pane_state()
    {
        using var theme = new BundledTheme("void");
        var pane = new SettingsPaneViewModel(Descriptor(), NotConnectedSettingsClient.Instance);
        await pane.LoadAsync(TestContext.Current.CancellationToken);
        var window = Show(SettingsPaneView.Create(pane), 1000);

        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == SettingsPaneViewModel.NotConnectedText && t.IsEffectivelyVisible);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<StackPanel>(), p => p.Name == "SectionList");
        Frames.Save(window, "settings-empty-void");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_value_changed_from_its_default_carries_a_named_marker_that_follows_saves()
    {
        var pane = await LoadedAsync(null, (_hintDelay, "350"));
        var window = Show(SettingsPaneView.Create(pane), 1000);

        var changed = Marker(window, "client.hints.delay_ms");
        Assert.True(changed.IsVisible);
        Assert.Equal("Changed from the default, 500", AutomationProperties.GetName(changed));
        Assert.Contains(changed.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "changed");
        Assert.False(Marker(window, "backup.days").IsVisible);
        Assert.Contains("client.hints.delay_ms", window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));

        var days = window.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "backup.days value");
        days.Text = "14";
        var save = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Save backup.days");
        Assert.True(save.IsEffectivelyVisible);
        await pane.Rows.Single(r => r.Name == "backup.days").SaveAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.True(Marker(window, "backup.days").IsVisible);
        Assert.False(save.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Rows_show_their_scope_and_a_plain_label_with_the_key_in_mono()
    {
        var pane = await LoadedAsync();
        var view = SettingsPaneView.Create(pane);

        var hint = pane.Rows.Single(r => r.Name == "client.hints.delay_ms");
        var days = pane.Rows.Single(r => r.Name == "backup.days");
        Assert.Equal("Install scope", SettingsPaneView.ScopeOf(hint));
        Assert.Equal("Install scope", SettingsPaneView.ScopeOf(days));
        Assert.Equal("Project scope", SettingsPaneView.ScopeOf(pane.Rows.Single(r => r.Name == "backup.target")));
        Assert.Equal("Hints delay ms", SettingsPaneView.LabelOf(hint));
        Assert.Equal("Back end", SettingsPaneView.LabelOf(pane.Rows.Single(r => r.Name == "mail.back_end")));
        Assert.Equal("Cloudflare routing", SettingsPaneView.ChoiceText("cloudflare_routing"));

        var texts = view.GetLogicalDescendantsOfText();
        Assert.Contains("Install scope", texts);
        Assert.Contains("Project scope", texts);
        Assert.DoesNotContain("Personal", texts);
        Assert.DoesNotContain("Install-wide", texts);
        Assert.Contains("Client", texts);
        Assert.DoesNotContain(texts, t => t.Contains(" · ", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Below_the_narrow_width_the_settings_replace_the_section_list_and_escape_returns()
    {
        var pane = await LoadedAsync(null, (_hintDelay, "350"));
        var view = SettingsPaneView.Create(pane);
        var window = Show(view, 600);
        var editor = window.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "backup.days value");
        Assert.True(Sections(window)[0].IsEffectivelyVisible);
        Assert.False(editor.IsEffectivelyVisible);

        Sections(window)[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.ShowsDetail);
        Assert.True(editor.IsEffectivelyVisible);
        Assert.False(Sections(window)[0].IsEffectivelyVisible);

        editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.False(view.ShowsDetail);
        Assert.True(Sections(window)[0].IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_section_list_is_a_selectable_that_scrolls_to_and_focuses_a_section()
    {
        // The real spacing, so the three sections are taller than the window and the detail has to scroll.
        using var theme = new BundledTheme("void");
        var pane = await LoadedAsync(null, (_hintDelay, "350"));
        var view = SettingsPaneView.Create(pane);
        var window = Show(view, 600, 500);
        var changes = 0;
        view.Selection.Changed += (_, _) => changes++;

        Assert.Equal(3, view.Selection.Count);
        Assert.Equal(-1, view.Selection.Selected);

        // The shell's panes region finds the list through ISelectableHost, with no head-specific registration.
        Assert.Same(view.Selection, new PaneSelectable(window).Current);

        view.Selection.Select(2);
        Assert.Equal(2, view.Selection.Selected);
        Assert.True(changes > 0);
        Assert.Equal(["Mail"], window.GetVisualDescendants().OfType<ListRow>().Where(r => r.IsSelected).Select(r => r.TitleText.Text));

        view.Selection.Activate();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.ShowsDetail);
        var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
        Assert.Equal("mail.back_end value", AutomationProperties.GetName(focused));
        Assert.Contains(window.GetVisualDescendants().OfType<ScrollViewer>(), s => s.Offset.Y > 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Clicking_a_later_section_in_the_narrow_layout_scrolls_the_settings_to_it()
    {
        using var theme = new BundledTheme("void");
        var pane = await LoadedAsync();
        var view = SettingsPaneView.Create(pane);
        var window = Show(view, 600, 500);

        Sections(window)[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        Assert.True(view.ShowsDetail);
        Assert.Equal(2, view.Selection.Selected);
        Assert.Contains(window.GetVisualDescendants().OfType<ScrollViewer>(), s => s.IsEffectivelyVisible && s.Offset.Y > 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_selected_section_follows_its_key_through_a_search()
    {
        var pane = await LoadedAsync();
        var view = SettingsPaneView.Create(pane);
        var window = Show(view, 1000);

        view.Selection.Select(2);
        pane.Search = "domain";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, view.Selection.Count);
        Assert.Equal(0, view.Selection.Selected);

        pane.Search = "backup";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(-1, view.Selection.Selected);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<ListRow>(), r => r.IsSelected);
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_unsaved_draft_shows_the_saved_value_and_every_row_says_who_may_change_it()
    {
        var pane = await LoadedAsync();
        var window = Show(SettingsPaneView.Create(pane), 1000);
        var row = window.GetVisualDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == "backup.days");
        TextBlock Saved() => row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Saved value", StringComparison.Ordinal) == true);

        Assert.False(Saved().IsVisible);
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "An operator may change this");
        var target = window.GetVisualDescendants().OfType<Border>().Single(b => AutomationProperties.GetName(b) == "backup.target");
        Assert.Contains(target.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "The owner or an operator may change this");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Owner, Operator", StringComparison.Ordinal) == true);

        row.GetVisualDescendants().OfType<TextBox>().Single().Text = "21";
        Assert.True(Saved().IsVisible);
        Assert.Equal("Saved value 7", Saved().Text);
        window.Close();
    }
}

internal static class TextScan
{
    public static List<string> GetLogicalDescendantsOfText(this Control root) =>
        [.. Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(root).OfType<TextBlock>().Select(t => t.Text ?? string.Empty)];
}
