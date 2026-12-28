using Bazaar.Client.Input;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;

namespace Bazaar.Ex.Tests;

/// <summary>
/// The pure parts of the key and palette fixes: load-time validation of module mnemonics (doc 100 section 3.3), the core mnemonics a
/// module cannot take (doc 41 principle 5), the window commands and leader groups (Bazaar.Windows.md section 4, doc 100 section 3.2), the
/// palette's one row per command with module and availability (doc 41 principle 2), recency, and client.clipboard_in_text_inputs (doc 27).
/// </summary>
public class KeysAndPaletteTests
{
    private sealed class FakeModule(string id, bool throws = false, params ClientCommandContribution[] commands) : IClientModule
    {
        public ModuleManifest Manifest { get; } = new(
            id, "0.1.0", 1, [], [.. commands.Select(c => c.Id)], [], [], ModuleIsolation.InProcessCompiled,
            new HostRequirements(HostRequirements.CurrentSchemaVersion, ["windows", "linux"], ["x64"], []));

        public void Register(ClientModuleBuilder builder)
        {
            if (throws)
            {
                throw new InvalidOperationException("broken");
            }

            foreach (var command in commands)
            {
                builder.AddCommand(command);
            }
        }
    }

    private static IReadOnlyList<MnemonicAssignment> Effective(params ClientCommandContribution[] commands)
    {
        var resolution = MnemonicResolver.Resolve(MnemonicHeadSetup.Combine(commands));
        Assert.True(resolution.IsValid, string.Join("\n", resolution.Errors));
        return resolution.Effective;
    }

    [Fact]
    public void The_shell_defaults_pass_load_time_validation()
    {
        Assert.Empty(MnemonicHeadSetup.Validate([]));
    }

    [Theory]
    [InlineData("gmt")]
    [InlineData("iholds")]
    public void Load_time_validation_fails_a_module_mnemonic_with_a_reserved_first_key(string mnemonic)
    {
        var problems = MnemonicHeadSetup.Validate([new ClientCommandContribution("mod.x", "X", mnemonic)]);

        Assert.Contains(problems, p => p.Contains($"'{mnemonic}'", StringComparison.Ordinal));
        Assert.NotNull(MnemonicTable.Validate(mnemonic, "mod.x"));
        Assert.Null(MnemonicTable.Validate("memtransfer", "mod.x"));
    }

    [Fact]
    public void Load_time_validation_fails_a_reserved_alias_and_a_clash()
    {
        var problems = MnemonicHeadSetup.Validate(
        [
            new ClientCommandContribution("mod.x", "X", "xcmd", ["gx"]),
            new ClientCommandContribution("mod.y", "Y", "dashboard"),
        ]);

        Assert.Contains(problems, p => p.Contains("'gx'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'dashboard'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_module_cannot_take_a_core_mnemonic_and_the_shell_keeps_it()
    {
        var defaults = MnemonicHeadSetup.Defaults(
        [
            new ClientCommandContribution("mod.settings", "Other settings", "settings"),
            new ClientCommandContribution("mod.palette", "Paint palette", "palette"),
            new ClientCommandContribution("mod.z", "Zed", "zed", ["unread"]),
        ]);
        var resolution = MnemonicResolver.Resolve(defaults.Assignments);

        Assert.True(resolution.IsValid, string.Join("\n", resolution.Errors));
        Assert.Equal(3, defaults.Notices.Count);
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "settings" && a.CommandId == NavigationDefaults.SettingsCommandId);
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "palette" && a.CommandId == MnemonicTable.PaletteCommandId);
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "unread" && a.CommandId == NavigationDefaults.UnreadCommandId);
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "zed" && a.CommandId == "mod.z");
        Assert.Contains("type remap", MnemonicHeadHost.DroppedDefaultsNotice(defaults.Notices, []), StringComparison.Ordinal);
    }

    [Fact]
    public void The_module_that_owns_settings_keeps_its_mnemonic()
    {
        var defaults = MnemonicHeadSetup.Defaults([new ClientCommandContribution(NavigationDefaults.SettingsCommandId, "Settings", "settings")]);

        Assert.Empty(defaults.Notices);
        Assert.Empty(MnemonicHeadSetup.Validate([new ClientCommandContribution(NavigationDefaults.SettingsCommandId, "Settings", "settings")]));
    }

    [Fact]
    public void A_dropped_reserved_default_is_a_status_bar_line_not_only_a_log_line()
    {
        Assert.Null(MnemonicHeadHost.DroppedDefaultsNotice([], []));
        var one = MnemonicHeadHost.DroppedDefaultsNotice([], [new MnemonicNotice("mod.x|gmt|reserved", "x")]);
        Assert.Equal("The mnemonic gmt could not load; type remap to give its command another", one);
        var two = MnemonicHeadHost.DroppedDefaultsNotice([], [new MnemonicNotice("mod.x|gmt|reserved", "x"), new MnemonicNotice("mod.y|iy|reserved", "y")]);
        Assert.StartsWith("2 mnemonics could not load (gmt, iy)", two, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_commands_and_the_leader_groups_are_registered()
    {
        var effective = Effective();

        Assert.Contains(effective, a => a.Mnemonic == "w" && a.CommandId == NavigationDefaults.WindowMenuCommandId);
        Assert.Contains(effective, a => a.Mnemonic == "wc" && a.CommandId == NavigationDefaults.WindowChatCommandId);
        Assert.Contains(effective, a => a.Mnemonic == "wi" && a.CommandId == NavigationDefaults.WindowIdeCommandId);
        foreach (var group in new[] { " g", " w", " t", " p" })
        {
            Assert.Contains(effective, a => a.Mnemonic.StartsWith(group, StringComparison.Ordinal));
        }

        Assert.Contains(effective, a => a.Mnemonic == " p" && a.CommandId == MnemonicTable.PaletteCommandId);
        Assert.Contains(effective, a => a.Mnemonic == " tp" && a.CommandId == NavigationDefaults.ThemeCommandPrefix + "paper");
    }

    [Fact]
    public void The_window_menu_lists_only_the_window_commands_with_their_full_keys()
    {
        var effective = Effective(new ClientCommandContribution("nav.ryusei.workday", "RyuseiFuda Workday", "workday"));

        var sheet = WhichKey.ForGroup("Window", effective.Where(a => a.CommandId.StartsWith(NavigationDefaults.WindowMenuCommandId + ".", StringComparison.Ordinal)));

        Assert.Equal("Window", sheet.Title);
        Assert.Equal(["wc", "wi", "wp", "wr"], sheet.Sections.Single().Entries.Select(e => e.Keys));
    }

    [Fact]
    public void Palette_rows_are_one_per_command_with_aliases_module_and_availability()
    {
        var effective = Effective(new ClientCommandContribution("mod.on", "Mod on", "modon"));
        var catalog = new MnemonicCatalog
        {
            Modules = new Dictionary<string, string> { ["mod.on"] = "bazaar.mod" },
            Keywords = new Dictionary<string, IReadOnlyList<string>> { ["mod.on"] = ["oldword"] },
            NotLoaded = [new MnemonicCatalogEntry("mod.off", "Mod off", "modoff", "bazaar.off", [], ["offword"])],
        };

        var rows = MnemonicListing.Commands(effective, catalog, id => id != NavigationDefaults.SettingsCommandId);

        Assert.Equal(rows.Count, rows.Select(r => r.CommandId).Distinct().Count());
        var board = rows.Single(r => r.CommandId == NavigationDefaults.RyuseiBoardCommandId);
        Assert.Equal("ryuseifuda", board.Mnemonic);
        Assert.Contains("kanban", board.Aliases);
        Assert.Contains(" gk", board.Aliases);
        var on = rows.Single(r => r.CommandId == "mod.on");
        Assert.Equal("bazaar.mod", on.Module);
        Assert.True(on.Available);
        Assert.Equal(["oldword"], on.Keywords);
        Assert.False(rows.Single(r => r.CommandId == NavigationDefaults.SettingsCommandId).Available);
        var off = rows.Single(r => r.CommandId == "mod.off");
        Assert.False(off.Available);
        Assert.False(off.Loaded);
        Assert.Equal("bazaar.off", off.Module);
    }

    [Fact]
    public void A_palette_row_announces_command_mnemonic_module_and_availability_in_one_line()
    {
        var row = new MnemonicListRow("settings", "Settings", NavigationDefaults.SettingsCommandId, MnemonicTier.BuiltIn, "bazaar", false, false);

        Assert.Equal("Settings, settings, bazaar", MnemonicPaletteView.AccessibleNameOf(row));
        Assert.Equal("Settings, settings, bazaar, not available", MnemonicPaletteView.AccessibleNameOf(row with { Available = false }));
        Assert.Equal("Mod off, modoff, bazaar.off, not loaded", MnemonicPaletteView.AccessibleNameOf(
            new MnemonicListRow("modoff", "Mod off", "mod.off", MnemonicTier.BuiltIn, "bazaar.off", false, false) { Module = "bazaar.off", Available = false, Loaded = false }));
    }

    [Fact]
    public void The_palette_search_matches_keywords_and_aliases_and_boosts_recent_commands()
    {
        var rows = MnemonicListing.Commands(Effective(new ClientCommandContribution("mod.on", "Mod on", "modon") { Keywords = ["oldword"] }), new MnemonicCatalog
        {
            Keywords = new Dictionary<string, IReadOnlyList<string>> { ["mod.on"] = ["oldword"] },
        }, _ => true);

        Assert.Equal("mod.on", MnemonicPalette.Filter(rows, "oldw")[0].CommandId);
        Assert.Equal(NavigationDefaults.RyuseiBoardCommandId, MnemonicPalette.Filter(rows, "kanban")[0].CommandId);

        // Recency: with no query the recent command is first; with a query it wins a tie in its rank.
        Assert.Equal(NavigationDefaults.RemapCommandId, MnemonicPalette.Filter(rows, string.Empty, [NavigationDefaults.RemapCommandId])[0].CommandId);
        var plain = MnemonicPalette.Filter(rows, "focus").Select(r => r.CommandId).ToList();
        var last = plain.Last(id => id.StartsWith(NavigationDefaults.WindowMenuCommandId + ".", StringComparison.Ordinal));
        Assert.NotEqual(last, plain[0]);
        var boosted = MnemonicPalette.Filter(rows, "focus", [last]).Select(r => r.CommandId).ToList();
        Assert.Equal(last, boosted[0]);
    }

    [Fact]
    public void The_catalog_names_loaded_modules_and_lists_the_commands_of_modules_that_did_not_load()
    {
        var on = new FakeModule("bazaar.on", false, new ClientCommandContribution("on.cmd", "On", "oncmd") { Keywords = ["onword"] });
        var off = new FakeModule("bazaar.off", false, new ClientCommandContribution("off.cmd", "Off", "offcmd"));
        var broken = new FakeModule("bazaar.broken", true, new ClientCommandContribution("broken.cmd", "Broken", "brk"));

        var catalog = MnemonicCatalog.FromModules([on, off, broken], ["bazaar.on"], id => id == "on.cmd");

        Assert.Equal("bazaar.on", catalog.ModuleOf("on.cmd"));
        Assert.Equal("bazaar", catalog.ModuleOf("nav.settings"));
        Assert.Equal(["onword"], catalog.KeywordsOf("on.cmd"));
        var entry = Assert.Single(catalog.NotLoaded);
        Assert.Equal(("off.cmd", "offcmd", "bazaar.off"), (entry.CommandId, entry.Mnemonic, entry.Module));
        Assert.True(catalog.IsAvailable("on.cmd"));
        Assert.False(catalog.IsAvailable("other"));
    }

    [Fact]
    public void The_clipboard_setting_is_read_and_checked()
    {
        Assert.True(MnemonicKeySettings.Read(_ => null, MnemonicKeySettings.ClientLeaderKey).ClipboardInTextInputs);
        Assert.False(MnemonicKeySettings.Read(k => k == MnemonicKeySettings.ClipboardKey ? "false" : null, MnemonicKeySettings.ClientLeaderKey).ClipboardInTextInputs);
        var bad = MnemonicKeySettings.Read(k => k == MnemonicKeySettings.ClipboardKey ? "maybe" : null, MnemonicKeySettings.ClientLeaderKey);
        Assert.True(bad.ClipboardInTextInputs);
        Assert.Contains(bad.Warnings, w => w.Contains(MnemonicKeySettings.ClipboardKey, StringComparison.Ordinal));

        Assert.True(MnemonicKeySettings.IsClipboardKey(KeyStroke.OfChar('v', KeyModifiers.Control)));
        Assert.True(MnemonicKeySettings.IsClipboardKey(KeyStroke.OfChar('z', KeyModifiers.Meta)));
        Assert.False(MnemonicKeySettings.IsClipboardKey(KeyStroke.OfChar('v')));
        Assert.False(MnemonicKeySettings.IsClipboardKey(KeyStroke.OfChar('p', KeyModifiers.Control)));
    }
}
