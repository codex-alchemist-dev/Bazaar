using Bazaar.Client.Input;

namespace Bazaar.Ex;

/// <summary>What one key press did, in the terms a head needs: the outcome, an action or command to carry out, and the speech and overlay text.</summary>
/// <param name="Outcome">What happened to the key.</param>
/// <param name="Action">The action for the head, when there is one.</param>
/// <param name="CommandId">The executed command, for <see cref="RouteOutcome.Executed"/>.</param>
/// <param name="Speech">What a screen reader says, or null.</param>
/// <param name="Priority">How the speech interrupts.</param>
/// <param name="Overlay">The expansion of the pending keys ("Move to: Settings"), or null.</param>
/// <param name="AiSuggestFor">The typed text Shift+Enter asked suggestions for, or null.</param>
public sealed record MnemonicStep(
    RouteOutcome Outcome,
    RouterAction? Action,
    string? CommandId,
    string? Speech,
    AnnouncePriority Priority,
    string? Overlay,
    string? AiSuggestFor = null)
{
    /// <summary>The mode after the key.</summary>
    public InputMode Mode { get; init; } = InputMode.Normal;

    /// <summary>The count that applied (0 = none), so <c>3ngc</c> reaches the shell as row 3.</summary>
    public int Count { get; init; }

    /// <summary>Everything typed and not yet resolved, for the status bar: count, <c>g</c>, mnemonic, or <c>:</c> text.</summary>
    public string Pending { get; init; } = string.Empty;

    /// <summary>The typed text the key ran or failed on: the mnemonic for Executed, the attempt for NoMatch. Empty otherwise.</summary>
    public string Typed { get; init; } = string.Empty;

    /// <summary>The bindings the pending text can still become (the which-key hints).</summary>
    public IReadOnlyList<MnemonicBinding> Hints { get; init; } = [];
}

/// <summary>
/// The mnemonic state machine for one client, joined to its resolved assignments. Pure: a head feeds it key
/// strokes and carries out the returned step. No UI types, so every rule here is testable without Avalonia.
/// </summary>
public sealed class MnemonicSession
{
    private readonly KeyRouter _router;
    private readonly IReadOnlyList<MnemonicAssignment> _effective;
    private readonly MnemonicOptions _options;
    private string _typed = string.Empty;

    public MnemonicSession(MnemonicTable table, IReadOnlyList<MnemonicAssignment> effective, MnemonicOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(effective);
        _effective = effective;
        _options = options ?? MnemonicOptions.Default;
        _router = new KeyRouter(table);
    }

    public InputMode Mode => _router.Mode;

    /// <summary>The assignments in force: what the palette, which-key and status bar name.</summary>
    public IReadOnlyList<MnemonicAssignment> Effective => _effective;

    /// <summary>
    /// Puts the router back in Normal mode when the palette or Command mode closed by a route the router did not see (a click on the
    /// scrim, a pick with the mouse). Does nothing in Normal or Insert mode.
    /// </summary>
    public void ReturnToNormal()
    {
        if (_router.Mode is InputMode.Palette or InputMode.Command)
        {
            _router.Handle(KeyStroke.OfKey(NamedKey.Escape), new RouterContext());
        }

        _typed = string.Empty;
    }

    /// <summary>Builds a session from a resolution, or returns null when the resolution has errors. The palette key is validated here too.</summary>
    public static MnemonicSession? TryCreate(MnemonicResolution resolution, IEnumerable<KeyStroke> paletteKeys, MnemonicOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        var table = resolution.BuildTable(paletteKeys);
        return table is null ? null : new MnemonicSession(table, resolution.Effective, options);
    }

    /// <summary>The text typed so far toward a mnemonic. Empty when nothing is pending.</summary>
    public string Typed => _typed;

    public MnemonicStep Handle(KeyStroke key, RouterContext context)
    {
        if (_options.AiSuggestEnabled
            && key.Named == NamedKey.Enter
            && (key.Modifiers & KeyModifiers.Shift) != 0
            && _typed.Length > 0)
        {
            // Shift+Enter asks for suggestions only. The router never sees it, so nothing runs (doc 41, section 4.12).
            return new MnemonicStep(
                RouteOutcome.Pending,
                null,
                null,
                $"Asking for suggestions for '{_typed}'.",
                AnnouncePriority.Polite,
                OverlayFor(_typed),
                _typed);
        }

        var before = _typed;
        var result = _router.Handle(key, context);
        _typed = result.Chord.Typed;
        var priority = result.Outcome is RouteOutcome.NoMatch or RouteOutcome.NoTarget
            ? AnnouncePriority.Assertive
            : AnnouncePriority.Polite;
        var typed = result.Outcome switch
        {
            // Enter runs what was typed; a leader sequence runs on its last key, which is part of the text.
            RouteOutcome.Executed or RouteOutcome.NoMatch => key.Character is char c ? before + c : before,
            _ => string.Empty,
        };
        return new MnemonicStep(
            result.Outcome,
            result.Action,
            result.CommandId,
            MnemonicFeedback.For(result, _effective),
            priority,
            OverlayFor(result.Chord.Typed))
        {
            Mode = result.Mode,
            Count = result.Count,
            Pending = result.Pending,
            Typed = typed,
            Hints = result.Chord.Hints,
        };
    }

    /// <summary>The expansion the overlay shows before Enter runs it. Null when nothing is typed or nothing matches yet.</summary>
    private string? OverlayFor(string typed)
    {
        if (typed.Length == 0)
        {
            return null;
        }

        var intent = MnemonicGrammar.Parse(typed, _effective, _options);
        return intent.Binding is null ? null : intent.Explanation;
    }
}
