using Bazaar.Client.Input;
using Bazaar.Client.Shell;

namespace Bazaar.Ex.Head;

/// <summary>
/// Writes each routing step to the status bar (doc 100 section 2): the mode in sentence case, the pending keys and count, the overlay
/// expansion, the key hints for what is pending, and a one-line notice when a key matched nothing. A finished or cancelled sequence
/// clears what belonged to it (<see cref="StatusBarModel.ClearTransient"/>).
/// </summary>
public static class MnemonicStatusFeed
{
    private static readonly KeyHint[] _insertHints = [new("Esc", "leave")];
    private static readonly KeyHint[] _commandHints = [new("Enter", "run"), new("Esc", "cancel")];
    private static readonly KeyHint[] _paletteHints = [new("Up  Down", "move"), new("Enter", "run"), new("Esc", "close")];
    private static readonly KeyHint[] _mnemonicHints = [new("Enter", "run"), new("Esc", "cancel")];
    private static readonly KeyHint[] _gHints = [new("g", "first"), new("t", "next tab"), new("T", "previous tab")];
    private static readonly KeyHint[] _countHints = [new("j  k", "move"), new("gt", "tab"), new("Esc", "cancel")];

    /// <summary>The mode chip's word: "Normal", "Insert", "Command" or "Palette". Never all caps (doc 101 section 1.1).</summary>
    public static string ModeName(InputMode mode) => mode switch
    {
        InputMode.Insert => "Insert",
        InputMode.Command => "Command",
        InputMode.Palette => "Palette",
        _ => "Normal",
    };

    /// <summary>The notice for a command nobody handles (doc 100 section 3.5): "No command runs kanban here".</summary>
    public static string NoHandler(string typed) => $"No command runs {typed} here";

    /// <summary>Applies one step to <paramref name="bar"/>; <paramref name="effective"/> names the commands in the hints and <paramref name="leader"/> is the leader key the labels show.</summary>
    public static void Apply(StatusBarModel bar, MnemonicStep step, IReadOnlyList<MnemonicAssignment>? effective = null, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(step);

        bar.Mode = ModeName(step.Mode);
        switch (step.Outcome)
        {
            case RouteOutcome.Executed:
            case RouteOutcome.Cancelled:
                bar.ClearTransient();
                bar.Hints = HintsFor(step, effective, leader);
                return;
            case RouteOutcome.NoMatch:
                bar.ClearTransient();
                bar.Notice = step.Typed.Length > 0 ? $"No command matches {WhichKey.KeyLabel(step.Typed, leader)}" : "No command matches that key";
                return;
            case RouteOutcome.NoTarget:
                bar.ClearTransient();
                bar.Notice = "Nothing here takes text input";
                return;
        }

        bar.Pending = WhichKey.KeyLabel(step.Pending, leader);
        bar.Overlay = step.Overlay ?? string.Empty;
        bar.Hints = HintsFor(step, effective, leader);
        bar.Notice = string.Empty;
    }

    /// <summary>The key hints for what the step leaves pending; the defaults when nothing is.</summary>
    public static IReadOnlyList<KeyHint> HintsFor(MnemonicStep step, IReadOnlyList<MnemonicAssignment>? effective = null, char leader = ' ')
    {
        ArgumentNullException.ThrowIfNull(step);
        switch (step.Mode)
        {
            case InputMode.Insert:
                return _insertHints;
            case InputMode.Command:
                return _commandHints;
            case InputMode.Palette:
                return _paletteHints;
        }

        if (step.Outcome == RouteOutcome.LeaderPending)
        {
            var next = step.Hints
                .Where(h => h.Mnemonic.Length > 1 && h.Mnemonic[0] == ' ')
                .GroupBy(h => h.Mnemonic[1])
                .Select(g => new KeyHint(
                    WhichKey.KeyLabel(g.Key.ToString(), leader),
                    g.Count() == 1 ? WhichKey.TitleOf(g.First().CommandId, effective ?? []) : "more"))
                .Take(3);
            return [.. next, new KeyHint("?", "all keys"), new KeyHint("Esc", "cancel")];
        }

        if (step.Outcome != RouteOutcome.Pending || step.Pending.Length == 0)
        {
            return StatusBarModel.DefaultHints;
        }

        if (step.Pending[^1] == 'g' && step.Hints.Count == 0)
        {
            return _gHints;
        }

        return char.IsAsciiDigit(step.Pending[^1]) && step.Hints.Count == 0 ? _countHints : _mnemonicHints;
    }
}
