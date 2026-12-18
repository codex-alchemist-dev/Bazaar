namespace Bazaar.Client.Input;

public enum InputMode
{
    Normal,
    Insert,
    Palette,

    /// <summary>Typing after <c>:</c> (doc 100, section 3.1). Enter runs the text as a mnemonic.</summary>
    Command,
}

public enum RouteOutcome
{
    /// <summary>Not handled here; the head delivers the key to the focused control or the OS.</summary>
    Passthrough,

    /// <summary>Handled here with no command. Check <see cref="RouteResult.Action"/>.</summary>
    Consumed,

    /// <summary>A mnemonic is being typed. <see cref="RouteResult.Chord"/> holds the hints.</summary>
    Pending,

    /// <summary>A mnemonic was executed (Enter). <see cref="RouteResult.CommandId"/> names it.</summary>
    Executed,

    /// <summary>Esc cancelled a pending mnemonic.</summary>
    Cancelled,

    /// <summary>The typed text matched nothing, or Enter found no exact mnemonic. Pending is cleared.</summary>
    NoMatch,

    /// <summary>'i' was pressed with nothing focusable to enter Insert on. Mode stays Normal.</summary>
    NoTarget,

    /// <summary>
    /// The leader (Space) is pending. The head shows which-key after <c>client.hints.delay_ms</c>; the router has no
    /// timer and the timeout never executes anything. <see cref="RouteResult.Chord"/> holds the group hints.
    /// </summary>
    LeaderPending,
}

public enum RouterActionKind
{
    FocusTextInput,
    ReleaseTextFocus,
    OpenPalette,
    ClosePalette,
    PaletteInput,
    PaletteBackspace,
    PaletteSelectNext,
    PaletteSelectPrevious,
    PaletteSubmit,

    /// <summary>Normal-mode <c>h</c> or <c>l</c>: move the active region. <see cref="RouterAction.Delta"/> is -1 or +1.</summary>
    MoveRegion,

    /// <summary>Normal-mode <c>j</c> or <c>k</c>: move the selection by <see cref="RouterAction.Delta"/> (the count, signed).</summary>
    MoveSelection,

    /// <summary><c>gg</c>: first item of the region (<see cref="RouterAction.Count"/> carries a leading count, like <c>3gg</c>).</summary>
    SelectFirst,

    /// <summary><c>G</c>: last item of the region (<see cref="RouterAction.Count"/> carries a leading count, like <c>5G</c>).</summary>
    SelectLast,

    /// <summary><c>gt</c>: next tab, or tab number <see cref="RouterAction.Count"/> when it is not 0.</summary>
    NextTab,

    /// <summary><c>gT</c>: previous tab, or tab number <see cref="RouterAction.Count"/> when it is not 0.</summary>
    PrevTab,

    /// <summary>Enter with an empty buffer: open or activate the selected item.</summary>
    Activate,

    /// <summary><c>?</c> or <c>Space ?</c>: show which-key now.</summary>
    ShowWhichKey,

    /// <summary>Hide which-key (the head sends nothing here yet; reserved for Esc handling in the head).</summary>
    HideWhichKey,

    /// <summary>
    /// Esc with nothing pending: clear the active region (back to nothing focused). Sent with <see cref="RouteOutcome.Passthrough"/>:
    /// the focused control gets Esc first and the head applies this only when nothing handled the key.
    /// </summary>
    ClearRegion,

    /// <summary><c>:</c> pressed: Command mode started.</summary>
    EnterCommand,

    /// <summary>A character was typed in Command mode (<see cref="RouterAction.Character"/>).</summary>
    CommandInput,

    /// <summary>Backspace in Command mode removed the last character.</summary>
    CommandBackspace,
}

/// <param name="Kind">What the head should do.</param>
/// <param name="Character">The typed character for the input actions.</param>
/// <param name="Delta">Signed step for the move actions (region: -1 or +1; selection: the count).</param>
/// <param name="Count">The count that preceded the motion; 0 means none (so <c>gt</c> is next, <c>2gt</c> is tab 2).</param>
public sealed record RouterAction(RouterActionKind Kind, char? Character = null, int Delta = 0, int Count = 0);

/// <summary>What the head knows about focus and composition at the time of the key press.</summary>
public sealed record RouterContext(bool TextInputFocused = false, bool HasFocusableTextInput = false, bool ImeComposing = false);

/// <summary>Typed text of the pending mnemonic and the bindings it can still become (the which-key hints).</summary>
public sealed record ChordState(string Typed, IReadOnlyList<MnemonicBinding> Hints)
{
    public static ChordState Empty { get; } = new(string.Empty, []);

    public bool IsEmpty => Typed.Length == 0;
}

/// <param name="Outcome">What happened to the key.</param>
/// <param name="Mode">The mode after the key.</param>
/// <param name="Chord">The typed mnemonic text and the bindings it can still become.</param>
/// <param name="Action">The action for the head, when there is one.</param>
/// <param name="CommandId">The executed command, for <see cref="RouteOutcome.Executed"/>.</param>
/// <param name="Count">The count that applied to this result (0 = none). Set on Executed so <c>3ngc</c> reaches the shell.</param>
/// <param name="Pending">Everything typed and not yet resolved, for the status line: count, <c>g</c>, mnemonic, or <c>:</c> text.</param>
public sealed record RouteResult(
    RouteOutcome Outcome,
    InputMode Mode,
    ChordState Chord,
    RouterAction? Action = null,
    string? CommandId = null,
    int Count = 0,
    string Pending = "");

/// <summary>
/// Key router and mode state machine. Pure: no timers, no UI types. The head calls
/// <see cref="Handle"/> for each key press and carries out the returned action.
/// </summary>
/// <remarks>
/// Modes (doc 100, section 3.1): Normal (nothing focused; motions, leader, mnemonic letters), Insert (any
/// focused text input), Command (after <c>:</c>), Palette (fuzzy palette open). Mnemonics execute on Enter,
/// except a leader sequence that exactly matches a binding with no longer candidate. Esc cancels pending
/// keys, leaves a mode, and with nothing pending clears the active region. IME composition is never intercepted.
/// </remarks>
public sealed class KeyRouter
{
    /// <summary>The largest count a motion takes (<c>999j</c>).</summary>
    public const int MaxCount = 999;

    private const char _leader = ' ';

    private readonly MnemonicTable _table;
    private string _typed = string.Empty;
    private string _command = string.Empty;
    private int _count;
    private bool _gPending;

    public KeyRouter(MnemonicTable table)
    {
        _table = table;
    }

    public InputMode Mode { get; private set; } = InputMode.Normal;

    public ChordState Chord
    {
        get
        {
            var text = Mode == InputMode.Command ? _command : _typed;
            return text.Length == 0 ? ChordState.Empty : new ChordState(text, _table.CandidatesFor(text));
        }
    }

    public RouteResult Handle(KeyStroke key, RouterContext context)
    {
        if (context.ImeComposing)
        {
            return Result(RouteOutcome.Passthrough);
        }

        SyncFocus(context);

        return Mode switch
        {
            InputMode.Insert => HandleInsert(key),
            InputMode.Palette => HandlePalette(key),
            InputMode.Command => HandleCommand(key),
            _ => HandleNormal(key, context),
        };
    }

    private void SyncFocus(RouterContext context)
    {
        if (Mode == InputMode.Palette)
        {
            return;
        }

        if (context.TextInputFocused)
        {
            EnterMode(InputMode.Insert);
        }
        else if (Mode == InputMode.Insert)
        {
            Mode = InputMode.Normal;
        }
    }

    private RouteResult HandleInsert(KeyStroke key)
    {
        if (key.Named == NamedKey.Escape && !key.HasChordModifier)
        {
            Mode = InputMode.Normal;
            return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.ReleaseTextFocus));
        }

        return Result(RouteOutcome.Passthrough);
    }

    private RouteResult HandlePalette(KeyStroke key)
    {
        if (key.HasChordModifier)
        {
            return Result(RouteOutcome.Passthrough);
        }

        switch (key.Named)
        {
            case NamedKey.Escape:
                Mode = InputMode.Normal;
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.ClosePalette));
            case NamedKey.Enter:
                Mode = InputMode.Normal;
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PaletteSubmit));
            case NamedKey.Backspace:
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PaletteBackspace));
            case NamedKey.Up:
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PaletteSelectPrevious));
            case NamedKey.Down:
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PaletteSelectNext));
            case NamedKey.None when key.Character is char c:
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PaletteInput, c));
            default:
                return Result(RouteOutcome.Passthrough);
        }
    }

    /// <summary>Command mode: typed text after <c>:</c>. This is the only way to type a mnemonic that starts with h, j, k, l or G.</summary>
    private RouteResult HandleCommand(KeyStroke key)
    {
        if (key.HasChordModifier)
        {
            return Result(RouteOutcome.Passthrough);
        }

        switch (key.Named)
        {
            case NamedKey.Escape:
                LeaveCommand();
                ClearPending();
                return Result(RouteOutcome.Cancelled);

            case NamedKey.Enter:
                var text = _command;
                var count = _count;
                LeaveCommand();
                ClearPending();
                return Execute(text, count);

            case NamedKey.Backspace:
                if (_command.Length == 0)
                {
                    LeaveCommand();
                    ClearPending();
                    return Result(RouteOutcome.Cancelled);
                }

                _command = _command[..^1];
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.CommandBackspace));

            case NamedKey.None when key.Character is char c:
                _command += c;
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.CommandInput, c));

            default:
                return Result(RouteOutcome.Passthrough);
        }
    }

    private RouteResult HandleNormal(KeyStroke key, RouterContext context)
    {
        if (key.HasChordModifier)
        {
            return Result(RouteOutcome.Passthrough);
        }

        switch (key.Named)
        {
            case NamedKey.Escape:
                if (HasPending)
                {
                    ClearPending();
                    return Result(RouteOutcome.Cancelled);
                }

                // Passthrough so an open dialog or control sees Esc first; the head clears the region only when
                // nothing else took the key.
                return Result(RouteOutcome.Passthrough, new RouterAction(RouterActionKind.ClearRegion));

            case NamedKey.Enter:
                if (_typed.Length > 0)
                {
                    var typed = _typed;
                    var count = _count;
                    ClearPending();
                    return Execute(typed, count);
                }

                if (HasPending)
                {
                    ClearPending();
                    return Result(RouteOutcome.Cancelled);
                }

                // Passthrough so a focused button or dialog default still gets Enter; the head applies Activate
                // only when nothing else handled the key.
                return Result(RouteOutcome.Passthrough, new RouterAction(RouterActionKind.Activate));

            case NamedKey.Backspace:
                if (!HasPending)
                {
                    return Result(RouteOutcome.Passthrough);
                }

                if (_typed.Length > 0)
                {
                    _typed = _typed[..^1];
                }
                else if (_gPending)
                {
                    _gPending = false;
                }
                else
                {
                    _count /= 10;
                }

                return HasPending ? PendingResult() : Result(RouteOutcome.Cancelled);

            case NamedKey.None:
                return HandlePrintable(key.Character, context);

            default:
                // Any other named key ends pending keys and goes to the focused control.
                ClearPending();
                return Result(RouteOutcome.Passthrough);
        }
    }

    private RouteResult HandlePrintable(char? character, RouterContext context)
    {
        if (character is not char c)
        {
            return Result(RouteOutcome.Passthrough);
        }

        if (_typed.Length > 0)
        {
            return ExtendMnemonic(c);
        }

        if (_gPending)
        {
            return HandleGPrefix(c);
        }

        // A mnemonic that itself starts with this digit wins over a count (doc 41, section 4.12).
        if (char.IsAsciiDigit(c) && (_count > 0 || (c != '0' && _table.CandidatesFor(c.ToString()).Count == 0)))
        {
            _count = Math.Min((_count * 10) + (c - '0'), MaxCount);
            return PendingResult();
        }

        switch (c)
        {
            case 'h':
            case 'l':
                var region = _count;
                ClearPending();
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.MoveRegion, Delta: c == 'l' ? 1 : -1, Count: region), count: region);

            case 'j':
            case 'k':
                var steps = Math.Max(_count, 1);
                var given = _count;
                ClearPending();
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.MoveSelection, Delta: c == 'j' ? steps : -steps, Count: given), count: given);

            case 'g':
                _gPending = true;
                return PendingResult();

            case 'G':
                var last = _count;
                ClearPending();
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.SelectLast, Count: last), count: last);

            case '?':
                ClearPending();
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.ShowWhichKey));

            case ':':
                _command = string.Empty;
                Mode = InputMode.Command;
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.EnterCommand));

            case MnemonicTable.ReservedInsertKey:
                ClearPending();
                if (!context.HasFocusableTextInput)
                {
                    return Result(RouteOutcome.NoTarget);
                }

                Mode = InputMode.Insert;
                return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.FocusTextInput));

            case _leader:
                _typed = _leader.ToString();
                return PendingResult();

            default:
                return ExtendMnemonic(c);
        }
    }

    /// <summary>The key after <c>g</c>: gg, gt, gT. Anything else drops the prefix and the count.</summary>
    private RouteResult HandleGPrefix(char c)
    {
        var count = _count;
        ClearPending();
        return c switch
        {
            'g' => Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.SelectFirst, Count: count), count: count),
            't' => Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.NextTab, Count: count), count: count),
            'T' => Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.PrevTab, Count: count), count: count),
            _ => Result(RouteOutcome.NoMatch),
        };
    }

    /// <summary>Typing a mnemonic (Normal mode buffer, which includes a leader sequence that starts with Space).</summary>
    private RouteResult ExtendMnemonic(char c)
    {
        var inLeader = _typed.Length > 0 && _typed[0] == _leader;

        if (inLeader && _typed.Length == 1 && c == '?')
        {
            var count = _count;
            ClearPending();
            return Result(RouteOutcome.Consumed, new RouterAction(RouterActionKind.ShowWhichKey), count: count);
        }

        var next = _typed + c;
        var candidates = _table.CandidatesFor(next);
        if (candidates.Count == 0 || (_typed.Length == 0 && MnemonicTable.RequiresCommandPrefix(c)))
        {
            ClearPending();
            return Result(RouteOutcome.NoMatch);
        }

        _typed = next;

        // A leader sequence that is exactly one binding with nothing longer needs no Enter.
        if (next[0] == _leader && candidates.Count == 1 && _table.Exact(next) is not null)
        {
            var count = _count;
            ClearPending();
            return Execute(next, count);
        }

        return PendingResult();
    }

    private RouteResult Execute(string typed, int count)
    {
        var binding = _table.Exact(typed);
        if (binding is null)
        {
            return Result(RouteOutcome.NoMatch);
        }

        if (binding.CommandId == MnemonicTable.PaletteCommandId)
        {
            Mode = InputMode.Palette;
            return Result(RouteOutcome.Executed, new RouterAction(RouterActionKind.OpenPalette), binding.CommandId, count);
        }

        return Result(RouteOutcome.Executed, null, binding.CommandId, count);
    }

    private bool HasPending => _typed.Length > 0 || _count > 0 || _gPending;

    // LeaderPending is the bare leader (which-key timer starts); a longer leader sequence is an ordinary Pending
    // whose Chord hints already list the group.
    private RouteResult PendingResult() =>
        Result(_typed == _leader.ToString() ? RouteOutcome.LeaderPending : RouteOutcome.Pending);

    private void LeaveCommand()
    {
        Mode = InputMode.Normal;
        _command = string.Empty;
    }

    private void ClearPending()
    {
        _typed = string.Empty;
        _count = 0;
        _gPending = false;
    }

    private void EnterMode(InputMode mode)
    {
        Mode = mode;
        _command = string.Empty;
        ClearPending();
    }

    private string PendingText =>
        Mode == InputMode.Command
            ? ":" + _command
            : (_count > 0 ? _count.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty) + (_gPending ? "g" : string.Empty) + _typed;

    private RouteResult Result(RouteOutcome outcome, RouterAction? action = null, string? commandId = null, int? count = null) =>
        new(outcome, Mode, Chord, action, commandId, count ?? _count, PendingText);
}
