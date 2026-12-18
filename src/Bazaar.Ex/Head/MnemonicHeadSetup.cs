using Avalonia.Controls;
using Bazaar.Client.Input;
using Bazaar.Contracts.Modules;

namespace Bazaar.Ex.Head;

/// <summary>The combined default mnemonics a head starts from, and the contributed mnemonics the shell kept for itself.</summary>
public sealed record MnemonicDefaults(IReadOnlyList<MnemonicAssignment> Assignments, IReadOnlyList<MnemonicNotice> Notices);

/// <summary>
/// The one call a head makes to get keyboard mnemonics (doc 41 section 4.12). It gathers the first-party navigation defaults, the
/// commands the loaded client modules contributed and the saved remaps into a <see cref="MnemonicRuntime"/>, then creates a
/// <see cref="MnemonicShell"/> whose palette and screen-reader region live in the panel the head provides. The head decides what
/// a chosen command does by listening to <see cref="MnemonicShell.CommandInvoked"/>.
/// </summary>
public static class MnemonicHeadSetup
{
    /// <summary>The typed mnemonic that opens the command palette. It is a core mnemonic: a module cannot take it.</summary>
    public const string PaletteMnemonic = "palette";

    /// <summary>The file, inside a head's state folder, that holds this person's mnemonic remaps.</summary>
    public const string OverridesFileName = "mnemonics.json";

    /// <summary>
    /// The shell's navigation defaults plus the commands the modules contributed, plus the typed <see cref="PaletteMnemonic"/> that
    /// opens the palette (doc 100 section 3.1: <c>Space Space</c> or the <c>palette</c> command). A module that contributes one of the
    /// shell's own navigation commands (the Constellation opens itself, for one) owns it: the shell's primary default for that id is
    /// dropped, so the same command is not assigned twice in one tier. The shell's aliases and leader groups for it stay unless a
    /// contributed mnemonic already uses the same text, so <c>mgc1</c> and <c>3ngc</c> keep working when the GC module owns
    /// <c>nav.gc.first</c>. A contributed mnemonic that is one of the shell's core mnemonics (<see cref="NavigationDefaults.CoreMnemonics"/>)
    /// for another command is left out: a module cannot take <c>settings</c>, <c>unread</c> or the palette opener (doc 41 principle 5).
    /// </summary>
    public static IReadOnlyList<MnemonicAssignment> Combine(IEnumerable<ClientCommandContribution> moduleCommands) => Defaults(moduleCommands).Assignments;

    /// <summary>
    /// What <see cref="Combine"/> returns, with one notice for each contributed mnemonic the shell kept for itself, so a head can show
    /// why a module command lost its mnemonic.
    /// </summary>
    public static MnemonicDefaults Defaults(IEnumerable<ClientCommandContribution> moduleCommands)
    {
        ArgumentNullException.ThrowIfNull(moduleCommands);
        var notices = new List<MnemonicNotice>();
        var contributed = new List<MnemonicAssignment>();
        foreach (var assignment in MnemonicAssignment.FromContributions(moduleCommands))
        {
            if (NavigationDefaults.CoreMnemonics.TryGetValue(assignment.Mnemonic, out var core) && core != assignment.CommandId)
            {
                notices.Add(new MnemonicNotice(
                    $"{assignment.CommandId}|{assignment.Mnemonic}|core",
                    $"Mnemonic '{assignment.Mnemonic}' for '{assignment.CommandId}' is not used: the shell keeps it for '{core}'."));
                continue;
            }

            contributed.Add(assignment);
        }

        var owned = contributed.Where(a => !a.Alias).Select(a => a.CommandId).ToHashSet(StringComparer.Ordinal);
        var taken = contributed.Select(a => a.Mnemonic).ToHashSet(StringComparer.Ordinal);
        var palette = new MnemonicAssignment(MnemonicTable.PaletteCommandId, WhichKey.PaletteTitle, PaletteMnemonic, MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource);
        var assignments = NavigationDefaults.Assignments
            .Append(palette)
            .Concat(NavigationDefaults.RailAliases)
            .Concat(NavigationDefaults.LeaderGroups)
            .Where(a => !owned.Contains(a.CommandId) || (a.Alias && !taken.Contains(a.Mnemonic)))
            .Concat(contributed)
            .ToList();
        return new MnemonicDefaults(assignments, notices);
    }

    /// <summary>
    /// The load-time validation of doc 100 section 3.3 and doc 27 ("Local mnemonic conflicts fail at load") for a set of module commands:
    /// every default mnemonic and alias the key table cannot hold (a reserved first key, a bad character), every core mnemonic a
    /// module tried to take, and every clash or conflict the combined defaults have. Empty when the defaults load whole. Tests run it over the full
    /// module set each head ships, so a shipped default that the table would drop fails the build.
    /// </summary>
    public static IReadOnlyList<string> Validate(IEnumerable<ClientCommandContribution> moduleCommands)
    {
        ArgumentNullException.ThrowIfNull(moduleCommands);
        var commands = moduleCommands.ToList();
        var problems = new List<string>();
        foreach (var command in commands)
        {
            foreach (var mnemonic in command.Aliases.Prepend(command.Mnemonic))
            {
                if (MnemonicTable.Validate(mnemonic, command.Id) is { } problem)
                {
                    problems.Add(problem);
                }
            }
        }

        var defaults = Defaults(commands);
        problems.AddRange(defaults.Notices.Select(n => n.Message));
        var resolution = MnemonicResolver.Resolve(defaults.Assignments);
        problems.AddRange(resolution.Errors);

        // A tie between two defaults is not an error at run time (the person chooses, doc 41 principle 6), but a shipped set must not
        // bring one: the validator refuses the set that introduces it.
        problems.AddRange(resolution.Conflicts.Select(c => c.Message));
        problems.AddRange(resolution.Notices.Select(n => n.Message));
        if (resolution.IsValid && resolution.BuildTable(MnemonicKeyOptions.Default.PaletteKeys) is null)
        {
            problems.Add("The combined mnemonics do not build a key table with the default palette keys.");
        }

        return problems.Distinct(StringComparer.Ordinal).ToList();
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
