using Avalonia.Input;
using Bazaar.Client.Input;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;

namespace Bazaar.Ex.Tests;

/// <summary>
/// The pure parts of the key layer (doc 100 section 3): the reserved first keys, the key settings, the key mapper for : ? and G, the
/// which-key lists, the status bar feed and the combined registry the heads start from.
/// </summary>
public class MnemonicKeyLayerTests
{
    private static MnemonicAssignment Assign(string command, string mnemonic, MnemonicTier tier, string source = "test") =>
        new(command, command, mnemonic, tier, source);

    private static MnemonicStep Step(RouteOutcome outcome) => new(outcome, null, null, null, default, null);

    private static Func<string, string?> Settings(params (string Key, string Value)[] values) =>
        key => values.FirstOrDefault(v => v.Key == key).Value;

    [Theory]
    [InlineData("git")]
    [InlineData("interrupts")]
    [InlineData("gmt")]
    public void A_module_mnemonic_with_a_reserved_first_key_is_dropped_with_a_notice_and_the_rest_stay_on(string mnemonic)
    {
        var resolution = MnemonicResolver.Resolve([.. NavigationDefaults.Assignments, Assign("mod.x", mnemonic, MnemonicTier.Module, "module:x")]);

        Assert.True(resolution.IsValid);
        Assert.DoesNotContain(resolution.Effective, a => a.CommandId == "mod.x");
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "settings");
        Assert.Contains(resolution.Notices, n => n.Message.Contains($"'{mnemonic}'", StringComparison.Ordinal) && n.Message.Contains("not used", StringComparison.Ordinal));
    }

    [Fact]
    public void A_person_remap_on_the_insert_key_is_an_error()
    {
        var resolution = MnemonicResolver.Resolve([Assign("nav.x", "ix", MnemonicTier.Person)]);

        Assert.False(resolution.IsValid);
        Assert.Contains(resolution.Errors, e => e.Contains("reserved", StringComparison.Ordinal));
    }

    [Fact]
    public void A_saved_person_remap_on_g_from_before_doc_100_is_dropped_and_the_other_remaps_survive()
    {
        var resolution = MnemonicResolver.Resolve(
        [
            .. NavigationDefaults.Assignments,
            Assign(NavigationDefaults.GcFirstCommandId, "gcx", MnemonicTier.Person, "person"),
            Assign(NavigationDefaults.SettingsCommandId, "cfg", MnemonicTier.Person, "person"),
        ]);

        Assert.True(resolution.IsValid);
        Assert.DoesNotContain(resolution.Effective, a => a.Mnemonic == "gcx");
        Assert.Contains(resolution.Effective, a => a.Mnemonic == "cfg" && a.CommandId == NavigationDefaults.SettingsCommandId);
        Assert.Contains(resolution.Notices, n => n.Message.Contains("'gcx'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_remapper_refuses_a_g_first_mnemonic_and_says_why()
    {
        var result = MnemonicRemapper.TryRemap(
            NavigationDefaults.Assignments, MnemonicOverrideDocument.Empty, NavigationDefaults.SettingsCommandId, "gs", [KeyStroke.OfChar('p')], actorIsOwner: false);

        Assert.False(result.Accepted);
        Assert.Contains("reserved motion key", result.Reason);
    }

    [Fact]
    public void Missing_key_settings_give_the_defaults_with_no_warning()
    {
        var keys = MnemonicKeySettings.Read(_ => null, MnemonicKeySettings.ClientLeaderKey);

        Assert.Equal("  ", keys.PaletteText);
        Assert.Equal(TimeSpan.FromMilliseconds(500), keys.HintDelay);
        Assert.Equal(' ', keys.Leader);
        Assert.Empty(keys.Warnings);
    }

    [Theory]
    [InlineData("Ctrl+P", "chords")]
    [InlineData("Space Tab", "not Space")]
    [InlineData("g p", "motion or reserved")]
    [InlineData("j j", "motion or reserved")]
    public void A_palette_key_that_is_a_chord_or_starts_with_a_motion_is_refused_and_the_default_applies(string stored, string reason)
    {
        var keys = MnemonicKeySettings.Read(Settings((MnemonicKeySettings.PaletteKey, stored)), MnemonicKeySettings.ClientLeaderKey);

        Assert.Equal("  ", keys.PaletteText);
        var warning = Assert.Single(keys.Warnings);
        Assert.Contains(MnemonicKeySettings.PaletteKey, warning);
        Assert.Contains(reason, warning);
    }

    [Fact]
    public void Valid_key_settings_are_used_and_a_long_delay_is_clamped()
    {
        var keys = MnemonicKeySettings.Read(
            Settings((MnemonicKeySettings.PaletteKey, "Space p"), (MnemonicKeySettings.HintDelayKey, "99999"), (MnemonicKeySettings.WindowsLeaderKey, ",")),
            MnemonicKeySettings.WindowsLeaderKey);

        Assert.Equal(" p", keys.PaletteText);
        Assert.Equal(TimeSpan.FromMilliseconds(MnemonicKeySettings.MaxHintDelayMs), keys.HintDelay);
        Assert.Equal(',', keys.Leader);
        Assert.Empty(keys.Warnings);
    }

    [Theory]
    [InlineData(MnemonicKeySettings.HintDelayKey, "soon")]
    [InlineData(MnemonicKeySettings.HintDelayKey, "-5")]
    [InlineData(MnemonicKeySettings.ClientLeaderKey, ":")]
    [InlineData(MnemonicKeySettings.ClientLeaderKey, "Ctrl")]
    public void A_bad_delay_or_leader_is_refused_with_a_warning(string key, string stored)
    {
        var keys = MnemonicKeySettings.Read(Settings((key, stored)), MnemonicKeySettings.ClientLeaderKey);

        Assert.Equal(TimeSpan.FromMilliseconds(500), keys.HintDelay);
        Assert.Equal(' ', keys.Leader);
        Assert.Contains(key, Assert.Single(keys.Warnings));
    }

    [Fact]
    public void The_key_definitions_name_the_heads_leader_setting()
    {
        var keys = MnemonicKeySettings.Definitions(MnemonicKeySettings.WindowsLeaderKey).Select(d => d.Key).ToList();

        Assert.Equal([MnemonicKeySettings.PaletteKey, MnemonicKeySettings.HintDelayKey, MnemonicKeySettings.WindowsLeaderKey, MnemonicKeySettings.ClipboardKey], keys);
    }

    [Theory]
    [InlineData(Key.OemSemicolon, null, Avalonia.Input.KeyModifiers.Shift, ':')]
    [InlineData(Key.OemSemicolon, null, Avalonia.Input.KeyModifiers.None, ';')]
    [InlineData(Key.OemQuestion, null, Avalonia.Input.KeyModifiers.Shift, '?')]
    [InlineData(Key.G, null, Avalonia.Input.KeyModifiers.Shift, 'G')]
    [InlineData(Key.G, "g", Avalonia.Input.KeyModifiers.Shift, 'g')]
    [InlineData(Key.G, "G", Avalonia.Input.KeyModifiers.Shift, 'G')]
    [InlineData(Key.Space, " ", Avalonia.Input.KeyModifiers.None, ' ')]
    public void The_key_mapper_reads_colon_question_mark_shifted_letters_and_space(Key key, string? symbol, Avalonia.Input.KeyModifiers modifiers, char expected)
    {
        Assert.True(MnemonicKeyMapper.TryMap(key, symbol, modifiers, out var stroke));
        Assert.Equal(expected, stroke.Character);
    }

    [Fact]
    public void Which_key_after_the_leader_lists_the_next_keys_and_always_offers_all_keys()
    {
        var effective = MnemonicHeadSetup.Combine([]);
        var sheet = WhichKey.ForPrefix(" ", [new MnemonicBinding("  ", MnemonicTable.PaletteCommandId)], effective);

        Assert.Equal("After Space", sheet.Title);
        var entries = Assert.Single(sheet.Sections).Entries;
        Assert.Equal([new WhichKeyEntry("Space", WhichKey.PaletteTitle), new WhichKeyEntry("?", "All keys")], entries);
    }

    [Fact]
    public void The_full_key_list_has_motions_modes_and_commands_typed_as_the_person_types_them()
    {
        var effective = MnemonicResolver.Resolve(MnemonicHeadSetup.Combine([new ClientCommandContribution("mod.log", "Show log", "logs")])).Effective;

        var sheet = WhichKey.ForAll(effective, "  ");

        Assert.Equal("Keys", sheet.Title);
        Assert.Equal(["Move", "Modes", "Commands"], sheet.Sections.Select(s => s.Heading));
        Assert.Contains(new WhichKeyEntry("Space Space", WhichKey.PaletteTitle), sheet.Sections[1].Entries);
        Assert.Contains(new WhichKeyEntry(":logs", "Show log"), sheet.Sections[2].Entries);
        Assert.Contains(new WhichKeyEntry("ngc1", "GC list, first chat"), sheet.Sections[2].Entries);
        Assert.DoesNotContain(sheet.Sections[2].Entries, e => e.Keys == "mgc1");
    }

    [Fact]
    public void The_status_feed_writes_the_mode_pending_keys_hints_and_notices()
    {
        var bar = new StatusBarModel { Notice = "old" };

        MnemonicStatusFeed.Apply(bar, Step(RouteOutcome.Pending) with { Mode = InputMode.Normal, Pending = "3g" });
        Assert.Equal("Normal", bar.Mode);
        Assert.Equal("3g", bar.Pending);
        Assert.Equal("", bar.Notice);
        Assert.Contains(bar.Hints, h => h.Keys == "t");

        MnemonicStatusFeed.Apply(bar, Step(RouteOutcome.NoMatch) with { Mode = InputMode.Normal, Typed = "zq" });
        Assert.Equal("", bar.Pending);
        Assert.Equal("No command matches zq", bar.Notice);

        MnemonicStatusFeed.Apply(bar, Step(RouteOutcome.Executed) with { Mode = InputMode.Palette });
        Assert.Equal("Palette", bar.Mode);
        Assert.Equal("", bar.Notice);
        Assert.Contains(bar.Hints, h => h.Keys == "Esc" && h.Label == "close");

        MnemonicStatusFeed.Apply(bar, Step(RouteOutcome.Executed) with { Mode = InputMode.Normal });
        Assert.Equal(StatusBarModel.DefaultHints, bar.Hints);
        Assert.Equal("No command runs Space x here", MnemonicStatusFeed.NoHandler(WhichKey.KeyLabel(" x")));
    }

    [Fact]
    public void The_combined_registry_keeps_the_rail_aliases_and_the_typed_palette_word()
    {
        var combined = MnemonicHeadSetup.Combine([]);

        Assert.Contains(combined, a => a.Mnemonic == "mgc1" && a.CommandId == NavigationDefaults.GcFirstCommandId && a.Alias);
        Assert.Contains(combined, a => a.Mnemonic == "ngc" && a.CommandId == NavigationDefaults.GcFirstCommandId && a.Alias);
        Assert.Contains(combined, a => a.Mnemonic == MnemonicHeadSetup.PaletteMnemonic && a.CommandId == MnemonicTable.PaletteCommandId);
        Assert.True(MnemonicResolver.Resolve(combined).IsValid);
    }

    [Fact]
    public void A_module_that_owns_the_first_chat_command_keeps_the_rail_aliases_it_does_not_take_itself()
    {
        var combined = MnemonicHeadSetup.Combine([new ClientCommandContribution(NavigationDefaults.GcFirstCommandId, "First chat", "mgc1")]);

        Assert.Single(combined, a => a.Mnemonic == "mgc1");
        Assert.Contains(combined, a => a.Mnemonic == "ngc" && a.Alias);
        Assert.DoesNotContain(combined, a => a.Mnemonic == "ngc1");
        Assert.True(MnemonicResolver.Resolve(combined).IsValid);
    }

    [Fact]
    public void A_punctuation_leader_reads_as_that_key_in_the_lists_and_the_status_bar()
    {
        var effective = MnemonicHeadSetup.Combine([]);

        Assert.Equal(", x", WhichKey.KeyLabel(" x", ','));
        Assert.Equal("Space x", WhichKey.KeyLabel(" x"));
        var all = WhichKey.ForAll(effective, "  ", ',');
        Assert.Contains(new WhichKeyEntry(",", "Leader"), all.Sections[1].Entries);
        Assert.Contains(new WhichKeyEntry(", ,", WhichKey.PaletteTitle), all.Sections[1].Entries);
        Assert.Equal("After ,", WhichKey.ForPrefix(" ", [], effective, ',').Title);

        var bar = new StatusBarModel();
        MnemonicStatusFeed.Apply(bar, Step(RouteOutcome.LeaderPending) with { Pending = " ", Hints = [new MnemonicBinding("  ", MnemonicTable.PaletteCommandId)] }, effective, ',');
        Assert.Equal(",", bar.Pending);
        Assert.Contains(new KeyHint(",", WhichKey.PaletteTitle), bar.Hints);
    }
}
