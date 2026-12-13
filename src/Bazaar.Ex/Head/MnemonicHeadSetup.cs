using Avalonia.Controls;
using Bazaar.Client.Input;
using Bazaar.Contracts.Modules;

namespace Bazaar.Ex.Head;

/// <summary>
/// The one call a head makes to get keyboard mnemonics (doc 41 section 4.12). It gathers the first-party navigation defaults, the
/// commands the loaded client modules contributed and the saved remaps into a <see cref="MnemonicRuntime"/>, then creates a
/// <see cref="MnemonicShell"/> whose palette and screen-reader region live in the panel the head provides. The head decides what
/// a chosen command does by listening to <see cref="MnemonicShell.CommandInvoked"/>.
/// </summary>
public static class MnemonicHeadSetup
{
    /// <summary>The typed mnemonic that opens the command palette. It is reserved: a module cannot take it.</summary>
    public const string PaletteMnemonic = "palette";

    /// <summary>The file, inside a head's state folder, that holds this person's mnemonic remaps.</summary>
    public const string OverridesFileName = "mnemonics.json";

    /// <summary>
    /// The shell's navigation defaults plus the commands the modules contributed, plus the typed <see cref="PaletteMnemonic"/> that
    /// opens the palette (doc 100 section 3.1: <c>Space Space</c> or the <c>palette</c> command). A module that contributes one of the
    /// shell's own navigation commands (the Constellation opens itself, for one) owns it: the shell's primary default for that id is
    /// dropped, so the same command is not assigned twice in one tier. The shell's aliases for it stay unless a contributed mnemonic
    /// already uses the same text, so <c>mgc1</c> and <c>3ngc</c> keep working when the GC module owns <c>nav.gc.first</c>.
    /// </summary>
    public static IReadOnlyList<MnemonicAssignment> Combine(IEnumerable<ClientCommandContribution> moduleCommands)
    {
        ArgumentNullException.ThrowIfNull(moduleCommands);
        var contributed = MnemonicAssignment.FromContributions(moduleCommands);
        var owned = contributed.Select(a => a.CommandId).ToHashSet(StringComparer.Ordinal);
        var taken = contributed.Select(a => a.Mnemonic).ToHashSet(StringComparer.Ordinal);
        var palette = taken.Contains(PaletteMnemonic)
            ? []
            : new[] { new MnemonicAssignment(MnemonicTable.PaletteCommandId, WhichKey.PaletteTitle, PaletteMnemonic, MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource) };
        return NavigationDefaults.Assignments
            .Concat(NavigationDefaults.RailAliases)
            .Where(a => !owned.Contains(a.CommandId) || (a.Alias && !taken.Contains(a.Mnemonic)))
            .Concat(contributed)
            .Concat(palette)
            .ToList();
    }

    /// <summary>
    /// Builds the runtime and the shell. The host's current content moves into a <see cref="MnemonicLayer"/> that also carries the
    /// palette (shown while open) and the screen-reader region, so call this after the head has set its content. Mnemonics stay off, and
    /// the reason is logged, when the combined defaults do not resolve.
    /// </summary>
    public static async Task<MnemonicShell> InstallAsync(
        TopLevel top,
        ContentControl host,
        IEnumerable<ClientCommandContribution> moduleCommands,
        string overridesPath,
        Action<string> log,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(top);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(moduleCommands);
        ArgumentException.ThrowIfNullOrWhiteSpace(overridesPath);
        ArgumentNullException.ThrowIfNull(log);

        // Combine adds the typed palette word, so the palette keys are the Space Space default (doc 100 section 3.1), not that word.
        var defaults = Combine(moduleCommands);
        var runtime = await MnemonicRuntime.CreateAsync(
            defaults,
            new FileMnemonicOverrideStore(overridesPath),
            MnemonicKeyOptions.Default.PaletteKeys,
            new MnemonicNoticeLog(message => log($"Bazaar: {message}")),
            ct: ct).ConfigureAwait(true);
        if (runtime.Warning is { } warning)
        {
            log($"Bazaar: {warning}");
        }

        var layer = MnemonicLayer.Install(host);
        var shell = new MnemonicShell(
            top,
            runtime,
            layer.LiveRegion,
            view =>
            {
                layer.ShowSheet(view);
                view.FocusQuery();
            },
            layer.HideSheet,
            layer: layer);
        layer.ScrimPressed += (_, _) => shell.ClosePalette();
        return shell;
    }
}
