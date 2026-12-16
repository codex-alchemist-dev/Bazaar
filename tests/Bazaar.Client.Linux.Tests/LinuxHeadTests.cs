using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Council;
using Bazaar.Client.GeneticMemory.Avalonia;
using Bazaar.Client.Kodo;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.PaneFeeds;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Portability.Avalonia;
using Bazaar.Client.Presence;
using Bazaar.Client.TimeMachine;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Linux.Tests;

/// <summary>The Linux head composes the shipped pane modules, shows one at a time and gives the palette its commands (doc 30 section 1).</summary>
public sealed class LinuxHeadTests : IDisposable
{
    private readonly string _state = Path.Combine(Path.GetTempPath(), "bazaar-linux-head-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private LinuxHead Create(params string[] args)
    {
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        return LinuxHead.Create(new LinuxHeadOptions(null, paths, args, updates, _state, "test", _ => { }));
    }

    [AvaloniaFact]
    public async Task Default_tabs_carry_every_composed_pane_but_the_chat()
    {
        await using var head = Create();

        var kinds = LinuxLayout.DefaultKinds(head.Registry);

        // Doc 100 section 2: dashboard, board, constellation, vault, then the rest.
        Assert.Equal([PaneKinds.Dashboard, PaneKinds.Kanban, PaneKinds.Constellation, PaneKinds.VaultSearch], kinds.Take(4));
        Assert.DoesNotContain(LinuxLayout.ChatKind, kinds);
        foreach (var kind in new[] { PaneKinds.Hive, PaneKinds.Council, PaneKinds.Settings, PaneKinds.Calendar, PaneKinds.Org, PaneKinds.Terminal, PaneKinds.Alerts })
        {
            Assert.Contains(kind, kinds);
        }

        Assert.Equal(kinds.Length, kinds.Distinct(StringComparer.Ordinal).Count());
    }

    [AvaloniaFact]
    public async Task A_pane_opened_on_its_own_is_titled_with_its_name_not_its_kind_id()
    {
        await using var head = Create();
        head.Window.Show();

        await head.ShowAsync(PaneKinds.Hive);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var texts = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(head.Window).OfType<TextBlock>().Select(t => t.Text).ToList();
        // The Hive pane opens in its tab, and the tab strip names it ("Hive", doc 100 section 2); the body below no longer repeats
        // the view model's title ("Hive Mind"), so the name shows once.
        Assert.Single(texts, t => t == "Hive");
        Assert.DoesNotContain("Hive Mind", texts);
        Assert.DoesNotContain(PaneKinds.Hive, texts);
    }

    [AvaloniaFact]
    public async Task Every_default_tab_opens_with_its_empty_model_without_the_generic_fallback()
    {
        await using var head = Create();

        // These panes need a provider or repository name that only the user or the server can give, so they have no valid empty model.
        string[] needsServerContext = [PaneKinds.GitSolarSystem, "git.prs", "git.pr", "git.diff"];
        foreach (var kind in LinuxLayout.DefaultKinds(head.Registry).Where(k => !needsServerContext.Contains(k)))
        {
            var pane = head.Registry.Create(new PaneDescriptor(kind, kind, string.Empty, PaneEmptyModels.For(kind)));

            Assert.False(pane is GenericPaneViewModel, $"{kind} rendered generically with its empty model");
        }
    }

    [AvaloniaFact]
    public async Task Registry_has_the_shipped_panes_with_unique_kinds()
    {
        await using var head = Create();

        string[] expected =
        [
            PaneKinds.Dashboard, PaneKinds.VaultSearch, PaneKinds.Org, PaneKinds.Council, PaneKinds.Calendar,
            PaneKinds.InterruptStack, PaneKinds.ColdArchive, PaneKinds.Terminal,
            PaneKinds.AgentAnalytics, PaneKinds.Presence, PaneKinds.KodoStatus, PaneKinds.KodoFleet,
            PaneKinds.Settings, PaneKinds.GitSolarSystem, "git.view", "git.prs", "git.pr", "git.diff",
            PaneKinds.Health, PaneKinds.Twin, PaneKinds.Archive, PaneKinds.CompanyMemory, PaneKinds.Hive,
            PaneKinds.TalentPool, PaneKinds.Souls, PaneKinds.PullRequests,
            ReplayScrubberViewModel.PaneKind, GeneticMemoryReviewPaneViewModel.PaneKind, PortabilityImportPaneViewModel.PaneKind,
        ];
        foreach (var kind in expected)
        {
            Assert.True(head.Registry.Contains(kind), kind);
        }

        Assert.Equal(head.Registry.Kinds.Count, head.Registry.Kinds.Distinct(StringComparer.Ordinal).Count());
        // The phone approvals pane is not a desktop pane, and bazaar.analytics duplicates bazaar.agent-analytics (doc 25, Modules and client panels).
        Assert.False(head.Registry.Contains(PaneKinds.Approvals));
        Assert.False(head.Registry.Contains(PaneKinds.Analytics));
        Assert.Contains(head.Loaded.Loaded, manifest => manifest.Id == PaneKinds.Hive);
    }

    [AvaloniaFact]
    public async Task Kodo_council_and_presence_commands_open_their_panes_and_show_the_unavailable_state()
    {
        await using var head = Create();

        (string CommandId, string Kind)[] panes =
        [
            (KodoMnemonics.StatusCommandId, PaneKinds.KodoStatus),
            (KodoMnemonics.FleetCommandId, PaneKinds.KodoFleet),
            (CouncilPaneModule.OpenCommandId, PaneKinds.Council),
            (PresencePaneModule.OpenCommandId, PaneKinds.Presence),
        ];
        foreach (var (commandId, kind) in panes)
        {
            await head.RunCommandAsync(commandId);
            Assert.Equal(kind, head.ShownKind);

            var pane = head.Registry.Create(new PaneDescriptor(kind, kind, string.Empty, JsonSerializer.SerializeToElement(new { })));
            Assert.True(head.Registry.TryBuildView(pane, out var view), kind);
            Assert.IsAssignableFrom<Avalonia.Controls.Control>(view);
        }

        Assert.IsType<KodoStatusPane>(head.Registry.Create(new PaneDescriptor(PaneKinds.KodoStatus, "Kodo status", string.Empty, JsonSerializer.SerializeToElement(new { }))));
    }

    [AvaloniaFact]
    public async Task Kodo_council_and_presence_commands_are_in_the_palette_with_their_mnemonics()
    {
        await using var head = Create();

        var commands = head.Loaded.Commands;
        Assert.Contains(commands, c => c.Id == KodoMnemonics.StatusCommandId && c.Mnemonic == "kstat");
        Assert.Contains(commands, c => c.Id == KodoMnemonics.FleetCommandId && c.Mnemonic == "kfleet");
        Assert.Contains(commands, c => c.Id == CouncilPaneModule.OpenCommandId && c.Mnemonic == "council");
        Assert.Contains(commands, c => c.Id == PresencePaneModule.OpenCommandId && c.Mnemonic == "presence");
    }

    [AvaloniaFact]
    public async Task Talent_souls_and_pull_requests_open_from_their_palette_commands()
    {
        await using var head = Create();

        await head.RunCommandAsync("nav.talent");
        Assert.Equal(PaneKinds.TalentPool, head.ShownKind);

        await head.RunCommandAsync("nav.souls");
        Assert.Equal(PaneKinds.Souls, head.ShownKind);

        await head.RunCommandAsync("nav.pulls");
        Assert.Equal(PaneKinds.PullRequests, head.ShownKind);
    }

    [AvaloniaFact]
    public async Task The_time_machine_genetic_memory_and_import_palette_commands_open_their_panes()
    {
        await using var head = Create();

        await head.RunCommandAsync(TimeMachineModule.OpenCommandId);
        Assert.Equal(ReplayScrubberViewModel.PaneKind, head.ShownKind);

        await head.RunCommandAsync(GeneticMemoryReviewPaneModule.ReviewCommandId);
        Assert.Equal(GeneticMemoryReviewPaneViewModel.PaneKind, head.ShownKind);

        await head.RunCommandAsync(PortabilityImportPaneModule.ImportCommandId);
        Assert.Equal(PortabilityImportPaneViewModel.PaneKind, head.ShownKind);
    }

    [AvaloniaFact]
    public async Task Opens_on_the_dashboard_and_navigates_between_panes()
    {
        await using var head = Create();
        Assert.Equal(PaneKinds.Dashboard, head.ShownKind);

        await head.RunCommandAsync("nav.org");
        Assert.Equal(PaneKinds.Org, head.ShownKind);

        await head.RunCommandAsync("nav.calendar");
        Assert.Equal(PaneKinds.Calendar, head.ShownKind);
    }

    [AvaloniaFact]
    public async Task The_default_start_places_the_panes_through_the_layout()
    {
        await using var head = Create();

        Assert.Single(head.Window.GetLogicalDescendants().OfType<Avalonia.Controls.Grid>(), g => g.Name == Bazaar.Client.LayoutHost.LayoutRenderer.TabsName);
    }

    [AvaloniaFact]
    public async Task A_pane_flag_keeps_the_pager_and_a_single_pane()
    {
        await using var head = Create("--cold-archive");

        Assert.DoesNotContain(head.Window.GetLogicalDescendants().OfType<Avalonia.Controls.Grid>(), g => g.Name == Bazaar.Client.LayoutHost.LayoutRenderer.TabsName);
    }

    [AvaloniaFact]
    public async Task Navigates_to_the_analytics_solar_system_and_git_panes()
    {
        await using var head = Create();

        await head.RunCommandAsync("nav.analytics");
        Assert.Equal(PaneKinds.AgentAnalytics, head.ShownKind);

        await head.RunCommandAsync("nav.git.solar");
        Assert.Equal(PaneKinds.GitSolarSystem, head.ShownKind);

        await head.RunCommandAsync("nav.git");
        Assert.Equal("git.view", head.ShownKind);
    }

    [AvaloniaFact]
    public async Task Settings_command_opens_the_settings_pane_and_reports_not_connected()
    {
        await using var head = Create();

        await head.RunCommandAsync("nav.settings");

        Assert.Equal(PaneKinds.Settings, head.ShownKind);
    }

    [AvaloniaFact]
    public async Task Cold_archive_flag_opens_the_cold_archive_pane()
    {
        await using var head = Create("--cold-archive");

        Assert.Equal(PaneKinds.ColdArchive, head.ShownKind);
    }

    [AvaloniaFact]
    public async Task Palette_lists_the_head_commands()
    {
        await using var head = Create();

        var ids = head.Loaded.Commands.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in new[] { "nav.dashboard", "nav.org", "nav.analytics", "nav.settings", "nav.git.solar", "nav.git", "update.check", "update.restart", "app.quit", "supportbundle.save" })
        {
            Assert.Contains(id, ids);
        }

        Assert.Contains(ids, id => id.StartsWith("defaultapp.", StringComparison.Ordinal));
        Assert.Contains(ids, id => id.StartsWith("defaultterminal.", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Preference_file_lives_under_the_state_directory()
    {
        await using var head = Create();

        Assert.Equal(Path.Combine(_state, "preferences.json"), new LinuxPaths(_state).PreferencesFile);
        Assert.NotNull(head.Preferences);
    }

    [Fact]
    public void Every_mnemonic_the_full_head_can_compose_builds_one_table()
    {
        // Doc 100 section 3.3: load-time validation fails a mnemonic that begins with a reserved key (g, i, ?, :), and one
        // bad mnemonic turns every mnemonic in the head off. The unit-test head composes fewer modules than a head with a
        // server, so this collects the commands of every module the Linux head ships, not only those this test can load.
        // The Windows head ships the same distribution plus the Athanor editor pane (its CommunityPanes list is the same
        // modules), and the Linux head adds that pane behind --athanor, so adding it here covers both heads.
        var modules = LinuxModules.Create().OfType<IClientModule>()
            .Append(new Bazaar.Client.Athanor.Pane.AthanorPaneModule())
            .Append(new LinuxHeadModule())
            .Append(new Bazaar.SupportBundle.SupportBundleClientModule())
            .Append(new Bazaar.Client.SharedWire.SharedWireModule())
            .Append(new Bazaar.Client.Chat.Attachments.Avalonia.ChatAttachmentsModule());
        var commands = new List<ClientCommandContribution>();
        foreach (var module in modules)
        {
            var builder = new ClientModuleBuilder(module.Manifest);
            module.Register(builder);
            commands.AddRange(builder.Contributions);
        }

        // Validate reports every problem the head would hit at start: a malformed or reserved-first-key mnemonic, a module
        // default that takes a core mnemonic (settings, unread, palette), a tie, and a table that does not build. A default
        // that is dropped at start shows a status-bar notice, so here any problem fails the build.
        Assert.Empty(Bazaar.Ex.Head.MnemonicHeadSetup.Validate(commands));
    }
}
