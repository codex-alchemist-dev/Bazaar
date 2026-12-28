using Bazaar.Client.Input;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;

namespace Bazaar.Ex.Tests;

/// <summary>
/// Mnemonic conflicts (doc 41 principle 6, DECIDED): two commands with the same default mnemonic are a conflict, the first keeps it until
/// the person chooses, the choice is stored as a remap that survives a restart, and the shell's reserved mnemonics still win outright.
/// </summary>
public class MnemonicConflictTests
{
    private static readonly KeyStroke[] _palette = [KeyStroke.OfChar(' '), KeyStroke.OfChar(' ')];

    // The shell's defaults with a module installed later that brings "dashboard", the shell's Dashboard mnemonic.
    private static IReadOnlyList<MnemonicAssignment> WithBuildDashboard() =>
        MnemonicHeadSetup.Combine([new ClientCommandContribution("builds.dash", "Build dashboard", "dashboard")]);

    private static MnemonicResolution Resolve(IReadOnlyList<MnemonicAssignment> defaults, MnemonicOverrideDocument document)
    {
        var titles = defaults.GroupBy(a => a.CommandId).ToDictionary(g => g.Key, g => g.First().Title);
        return MnemonicResolver.Resolve([.. defaults, .. FileMnemonicOverrideStore.ToAssignments(document, titles)]);
    }

    [Fact]
    public void A_later_module_that_ties_with_a_shell_mnemonic_is_a_conflict_and_the_shell_keeps_it_until_the_person_chooses()
    {
        var resolution = MnemonicResolver.Resolve(WithBuildDashboard());

        Assert.True(resolution.IsValid, string.Join("\n", resolution.Errors));
        var conflict = Assert.Single(resolution.Conflicts);
        Assert.Equal("dashboard", conflict.Mnemonic);
        Assert.Equal(NavigationDefaults.DashboardCommandId, conflict.Holder.CommandId);
        Assert.Equal("builds.dash", conflict.Challenger.CommandId);
        Assert.Equal(NavigationDefaults.DashboardCommandId, resolution.Effective.Single(a => a.Mnemonic == "dashboard").CommandId);
        Assert.DoesNotContain(resolution.Effective, a => a.CommandId == "builds.dash");
        Assert.NotNull(resolution.BuildTable(_palette));
    }

    [Fact]
    public void The_validator_still_refuses_a_shipped_set_that_brings_a_conflict()
    {
        var problems = MnemonicHeadSetup.Validate([new ClientCommandContribution("builds.dash", "Build dashboard", "dashboard")]);

        Assert.Contains(problems, p => p.Contains("'dashboard'", StringComparison.Ordinal) && p.Contains("builds.dash", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_person_remaps_on_one_mnemonic_stay_an_error()
    {
        var resolution = MnemonicResolver.Resolve(
        [
            new MnemonicAssignment("mod.a", "A", "nx", MnemonicTier.Person, "you"),
            new MnemonicAssignment("mod.b", "B", "nx", MnemonicTier.Person, "you"),
        ]);

        Assert.False(resolution.IsValid);
        Assert.Empty(resolution.Conflicts);
    }

    [Fact]
    public void Choosing_the_new_module_stores_a_remap_and_it_takes_the_mnemonic()
    {
        var defaults = WithBuildDashboard();

        var result = MnemonicRemapper.Keep(defaults, MnemonicOverrideDocument.Empty, "dashboard", "builds.dash", _palette);

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(new MnemonicOverride("builds.dash", "dashboard"), Assert.Single(result.Document.Overrides));
        var resolution = Resolve(defaults, result.Document);
        Assert.True(resolution.IsValid, string.Join("\n", resolution.Errors));
        Assert.Empty(resolution.Conflicts);
        Assert.Equal("builds.dash", resolution.Effective.Single(a => a.Mnemonic == "dashboard").CommandId);
        // The Dashboard lost its typed mnemonic but keeps its leader group, so it stays reachable.
        Assert.Contains(resolution.Effective, a => a.CommandId == NavigationDefaults.DashboardCommandId && a.Mnemonic == " gd");
    }

    [Fact]
    public void Choosing_the_shell_command_stores_a_remap_and_the_module_command_has_no_key_until_remapped()
    {
        var defaults = WithBuildDashboard();

        var kept = MnemonicRemapper.Keep(defaults, MnemonicOverrideDocument.Empty, "dashboard", NavigationDefaults.DashboardCommandId, _palette);
        var resolution = Resolve(defaults, kept.Document);

        Assert.True(kept.Accepted, kept.Reason);
        Assert.Empty(resolution.Conflicts);
        Assert.DoesNotContain(resolution.Effective, a => a.CommandId == "builds.dash");

        var remapped = MnemonicRemapper.TryRemap(defaults, kept.Document, "builds.dash", "bdash", _palette);

        Assert.True(remapped.Accepted, remapped.Reason);
        Assert.Contains(remapped.Document.Overrides, o => o.CommandId == NavigationDefaults.DashboardCommandId && o.Mnemonic == "dashboard");
        var after = Resolve(defaults, remapped.Document);
        Assert.Empty(after.Conflicts);
        Assert.Equal("builds.dash", after.Effective.Single(a => a.Mnemonic == "bdash").CommandId);
        Assert.Equal(NavigationDefaults.DashboardCommandId, after.Effective.Single(a => a.Mnemonic == "dashboard").CommandId);
    }

    [Fact]
    public void Remapping_the_keeper_back_to_its_contested_default_keeps_the_choice()
    {
        var defaults = WithBuildDashboard();
        var kept = MnemonicRemapper.Keep(defaults, MnemonicOverrideDocument.Empty, "dashboard", NavigationDefaults.DashboardCommandId, _palette).Document;

        var again = MnemonicRemapper.TryRemap(defaults, kept, NavigationDefaults.DashboardCommandId, "dashboard", _palette);

        Assert.True(again.Accepted, again.Reason);
        Assert.Empty(Resolve(defaults, again.Document).Conflicts);
    }

    [Fact]
    public void A_keeper_whose_tied_mnemonic_is_an_alias_keeps_it_as_an_alias_and_its_primary_does_not_move()
    {
        // "kanban" is the shell's alias for the RyuseiFuda board; a later module brings it as a primary mnemonic.
        var defaults = MnemonicHeadSetup.Combine([new ClientCommandContribution("kb.open", "Kanban import", "kanban")]);
        Assert.Equal("kb.open", Assert.Single(MnemonicResolver.Resolve(defaults).Conflicts).Challenger.CommandId);

        var result = MnemonicRemapper.Keep(defaults, MnemonicOverrideDocument.Empty, "kanban", NavigationDefaults.RyuseiBoardCommandId, _palette);
        var resolution = Resolve(defaults, result.Document);

        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(new MnemonicOverride(NavigationDefaults.RyuseiBoardCommandId, "kanban", Alias: true), Assert.Single(result.Document.Overrides));
        Assert.Empty(resolution.Conflicts);
        Assert.Contains(resolution.Effective, a => a.CommandId == NavigationDefaults.RyuseiBoardCommandId && a.Mnemonic == "ryuseifuda" && !a.Alias);
        Assert.Contains(resolution.Effective, a => a.CommandId == NavigationDefaults.RyuseiBoardCommandId && a.Mnemonic == "kanban" && a.Alias);

        // A later remap of the board's primary mnemonic leaves the kept alias alone; a reset undoes the choice too, and the conflict is back.
        var remapped = MnemonicRemapper.TryRemap(defaults, result.Document, NavigationDefaults.RyuseiBoardCommandId, "board", _palette);
        Assert.Contains(remapped.Document.Overrides, o => o.Alias && o.Mnemonic == "kanban");
        var reset = MnemonicRemapper.Reset(remapped.Document, NavigationDefaults.RyuseiBoardCommandId).Document;
        Assert.Empty(reset.Overrides);
        Assert.Single(Resolve(defaults, reset).Conflicts);
    }

    [Fact]
    public void Keep_is_refused_when_the_mnemonic_has_no_conflict_with_that_command()
    {
        var result = MnemonicRemapper.Keep(WithBuildDashboard(), MnemonicOverrideDocument.Empty, "settings", "builds.dash", _palette);

        Assert.False(result.Accepted);
        Assert.Same(MnemonicOverrideDocument.Empty, result.Document);
        Assert.Contains("nothing to choose", result.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("settings", NavigationDefaults.SettingsCommandId)]
    [InlineData("unread", NavigationDefaults.UnreadCommandId)]
    [InlineData("palette", MnemonicTable.PaletteCommandId)]
    public void A_reserved_shell_mnemonic_still_wins_with_no_conflict_to_choose(string mnemonic, string shellCommand)
    {
        var defaults = MnemonicHeadSetup.Defaults([new ClientCommandContribution("mod.x", "Module command", mnemonic)]);
        var resolution = MnemonicResolver.Resolve(defaults.Assignments);

        Assert.True(resolution.IsValid);
        Assert.Empty(resolution.Conflicts);
        Assert.Equal(shellCommand, resolution.Effective.Single(a => a.Mnemonic == mnemonic).CommandId);
        Assert.Single(defaults.Notices);
        Assert.False(MnemonicRemapper.Keep(defaults.Assignments, MnemonicOverrideDocument.Empty, mnemonic, "mod.x", _palette).Accepted);
    }

    [Fact]
    public async Task The_choice_is_saved_in_the_person_s_remap_file_and_holds_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "bazaar-conflicts", Guid.NewGuid().ToString("N") + ".json");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var first = await MnemonicRuntime.CreateAsync(WithBuildDashboard(), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);
            Assert.Single(first.Conflicts);
            Assert.Single(first.NewConflicts);

            var chosen = await first.ChooseAsync("dashboard", "builds.dash", ct);

            Assert.True(chosen.Accepted, chosen.Reason);
            Assert.Empty(first.Conflicts);
            Assert.Equal("builds.dash", first.Session!.Effective.Single(a => a.Mnemonic == "dashboard").CommandId);

            var restarted = await MnemonicRuntime.CreateAsync(WithBuildDashboard(), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);

            Assert.Null(restarted.Warning);
            Assert.Empty(restarted.Conflicts);
            Assert.Equal("builds.dash", restarted.Session!.Effective.Single(a => a.Mnemonic == "dashboard").CommandId);
            Assert.Contains("\"commandId\": \"builds.dash\"", await File.ReadAllTextAsync(path, ct), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_new_conflict_is_noticed_once_and_not_again_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "bazaar-conflicts", Guid.NewGuid().ToString("N") + ".json");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var first = await MnemonicRuntime.CreateAsync(WithBuildDashboard(), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);
            Assert.Single(first.NewConflicts);
            await first.MarkConflictsNoticedAsync(ct);
            Assert.Empty(first.NewConflicts);

            var restarted = await MnemonicRuntime.CreateAsync(WithBuildDashboard(), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);

            Assert.Single(restarted.Conflicts);
            Assert.Empty(restarted.NewConflicts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_kept_alias_the_command_no_longer_has_by_default_is_ignored_so_the_key_is_free_again()
    {
        var store = new FileMnemonicOverrideStore(Path.Combine(Path.GetTempPath(), "bazaar-conflicts", Guid.NewGuid().ToString("N") + ".json"));
        var ct = TestContext.Current.CancellationToken;
        await store.SaveAsync(MnemonicOverrideDocument.Empty with { Overrides = [new MnemonicOverride("mod.c", "kb", Alias: true)] }, ct);
        var defaults = new[] { new MnemonicAssignment("mod.c", "C", "cee", MnemonicTier.BuiltIn, "bazaar"), new MnemonicAssignment("mod.d", "D", "dee", MnemonicTier.BuiltIn, "bazaar") };

        var runtime = await MnemonicRuntime.CreateAsync(defaults, store, _palette, new MnemonicNoticeLog(_ => { }), ct: ct);

        Assert.DoesNotContain(runtime.Session!.Effective, a => a.Mnemonic == "kb");
        Assert.True((await runtime.RemapAsync("mod.d", "kb", ct)).Accepted);
    }

    [Fact]
    public async Task A_remap_file_that_was_ignored_at_load_is_not_overwritten_by_the_conflict_notice()
    {
        var path = Path.Combine(Path.GetTempPath(), "bazaar-conflicts", Guid.NewGuid().ToString("N") + ".json");
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string newer = "{\"version\": 2, \"overrides\": []}";
        await File.WriteAllTextAsync(path, newer, ct);
        try
        {
            var runtime = await MnemonicRuntime.CreateAsync(WithBuildDashboard(), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);
            Assert.NotNull(runtime.Warning);
            Assert.Single(runtime.NewConflicts);

            await runtime.MarkConflictsNoticedAsync(ct);

            Assert.Empty(runtime.NewConflicts);
            Assert.Equal(newer, await File.ReadAllTextAsync(path, ct));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Once_announced_the_holder_stays_the_holder_when_the_module_order_changes()
    {
        var path = Path.Combine(Path.GetTempPath(), "bazaar-conflicts", Guid.NewGuid().ToString("N") + ".json");
        var ct = TestContext.Current.CancellationToken;
        ClientCommandContribution zeta = new("zeta.dash", "Zeta dashboard", "dashtwo"), alpha = new("alpha.dash", "Alpha dashboard", "dashtwo");
        try
        {
            var first = await MnemonicRuntime.CreateAsync(MnemonicHeadSetup.Combine([zeta, alpha]), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);
            Assert.Equal("zeta.dash", Assert.Single(first.Conflicts).Holder.CommandId);
            await first.MarkConflictsNoticedAsync(ct);

            var reordered = await MnemonicRuntime.CreateAsync(MnemonicHeadSetup.Combine([alpha, zeta]), new FileMnemonicOverrideStore(path), _palette, new MnemonicNoticeLog(_ => { }), ct: ct);

            Assert.Equal("zeta.dash", Assert.Single(reordered.Conflicts).Holder.CommandId);
            Assert.Empty(reordered.NewConflicts);
            Assert.Equal("zeta.dash", reordered.Session!.Effective.Single(a => a.Mnemonic == "dashtwo").CommandId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void An_override_writes_its_alias_flag_only_when_set_and_reads_old_files()
    {
        var plain = System.Text.Json.JsonSerializer.Serialize(new MnemonicOverride("a", "x"));
        var alias = System.Text.Json.JsonSerializer.Serialize(new MnemonicOverride("a", "x", Alias: true));

        Assert.DoesNotContain("Alias", plain, StringComparison.Ordinal);
        Assert.Contains("\"Alias\":true", alias, StringComparison.Ordinal);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<MnemonicOverride>("{\"CommandId\":\"a\",\"Mnemonic\":\"x\"}")!.Alias);
    }

    [Fact]
    public void The_palette_rows_of_a_conflict_name_each_other_and_the_waiting_command_shows_the_shared_key()
    {
        var defaults = WithBuildDashboard();
        var resolution = MnemonicResolver.Resolve(defaults);

        var rows = MnemonicListing.Commands(resolution.Effective, MnemonicCatalog.Empty, _ => true, resolution.Conflicts, defaults);

        var holder = rows.Single(r => r.CommandId == NavigationDefaults.DashboardCommandId);
        var waiting = rows.Single(r => r.CommandId == "builds.dash");
        Assert.True(holder.Conflict!.Holds);
        Assert.Equal(["Build dashboard"], holder.Conflict.With);
        Assert.False(waiting.Conflict!.Holds);
        Assert.Equal("dashboard", waiting.Mnemonic);
        Assert.Equal([NavigationDefaults.DashboardCommandId, "builds.dash"], waiting.Conflict.Parties);
        Assert.Equal("Shares the key dashboard with Build dashboard. Choose which keeps it.", MnemonicPaletteView.ConflictCaptionOf(holder));
        Assert.Equal("Shares the key dashboard with Dashboard. Choose which keeps it.", MnemonicPaletteView.ConflictCaptionOf(waiting));
        Assert.Equal("Key shared", MnemonicPaletteView.StateTextOf(waiting));
        Assert.Equal(
            "Build dashboard, dashboard, bazaar, shares the key dashboard with Dashboard, choose which keeps it",
            MnemonicPaletteView.AccessibleNameOf(waiting));
    }

    [Fact]
    public void After_the_choice_the_command_that_lost_its_key_keeps_a_palette_row_with_no_key()
    {
        var defaults = WithBuildDashboard();
        var kept = MnemonicRemapper.Keep(defaults, MnemonicOverrideDocument.Empty, "dashboard", NavigationDefaults.DashboardCommandId, _palette).Document;
        var resolution = Resolve(defaults, kept);

        var rows = MnemonicListing.Commands(resolution.Effective, MnemonicCatalog.Empty, _ => true, resolution.Conflicts, defaults);

        var lost = rows[^1];
        Assert.Equal("builds.dash", lost.CommandId);
        Assert.Equal(string.Empty, lost.Mnemonic);
        Assert.Null(lost.Conflict);
        Assert.Equal("No key yet", MnemonicPaletteView.StateTextOf(lost));
        Assert.Equal("Build dashboard, bazaar, no key yet", MnemonicPaletteView.AccessibleNameOf(lost));
    }

    [Fact]
    public void The_status_notice_names_a_single_conflict_and_points_to_the_palette()
    {
        var conflicts = MnemonicResolver.Resolve(WithBuildDashboard()).Conflicts;

        Assert.Equal(
            "Dashboard and Build dashboard share the key dashboard; open the palette with Space Space to choose which keeps it",
            MnemonicHeadHost.ConflictNotice(conflicts, "Space Space"));
        Assert.Null(MnemonicHeadHost.ConflictNotice([], "Space Space"));
    }
}
