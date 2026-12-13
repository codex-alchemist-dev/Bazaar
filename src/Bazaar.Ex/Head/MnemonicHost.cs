using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Input;
using Bazaar.Client.LayoutHost;

namespace Bazaar.Ex.Head;

/// <summary>A command the keys asked for: its id, the count typed before it (0 = none) and the text that ran it, for notices.</summary>
public sealed record MnemonicCommand(string CommandId, int Count, string Typed)
{
    /// <summary>
    /// True when the key layer already carried the command out on the rail (doc 100 section 3.5: <c>ngc1</c>, <c>topgc</c>). The head
    /// still gets it, to bring the chat into view, but shows no "no command" notice when nothing else handles it.
    /// </summary>
    public bool Navigated { get; init; }
}

/// <summary>
/// Connects a <see cref="MnemonicSession"/> to a top-level window (doc 100 section 3). It sees keys on the tunnelling route, so it runs
/// before the focused control, and it only marks a key handled when the router consumed it, so text typed in Insert mode still reaches
/// the text box. A key the router passes through with an action (Enter to activate, Esc to clear the region) is carried out on the
/// bubbling route, and only when the focused control did not handle it. With <see cref="MnemonicKeyTargets"/> the motions drive the
/// shell's regions and tabs, every step is written to the status bar, and the which-key list is raised after the leader.
/// </summary>
public sealed class MnemonicHost : IDisposable
{
    private readonly TopLevel _top;
    private readonly MnemonicSession _session;
    private readonly IMnemonicAnnouncer _announcer;
    private readonly MnemonicKeyTargets? _targets;
    private RouterAction? _deferred;
    private KeyEventArgs? _deferredFor;
    private ITimer? _hintTimer;
    private int _hintGeneration;
    private bool _keysPending;

    public MnemonicHost(TopLevel top, MnemonicSession session, IMnemonicAnnouncer announcer, MnemonicKeyTargets? targets = null)
    {
        _top = top ?? throw new ArgumentNullException(nameof(top));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _announcer = announcer ?? throw new ArgumentNullException(nameof(announcer));
        _targets = targets;
        _top.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        _top.AddHandler(InputElement.KeyDownEvent, OnKeyDownBubbled, RoutingStrategies.Bubble, handledEventsToo: true);
        if (targets is not null)
        {
            targets.Regions.ActiveChanged += OnActiveChanged;
            targets.Regions.Activated += OnActivated;
            targets.StatusBar.Mode = MnemonicStatusFeed.ModeName(session.Mode);
            targets.StatusBar.Region = MnemonicKeyTargets.RegionName(targets.Regions.Active);
        }
    }

    /// <summary>A navigation or command mnemonic ran on Enter. The shell carries out the command.</summary>
    public event EventHandler<string>? CommandInvoked;

    /// <summary>The same command as <see cref="CommandInvoked"/>, with the count and the typed text.</summary>
    public event EventHandler<MnemonicCommand>? CommandRun;

    /// <summary>A palette or focus action the router asked for. Subscribed by the palette view.</summary>
    public event EventHandler<RouterAction>? ActionRaised;

    /// <summary>Shift+Enter asked for AI suggestions for the typed text. The suggestions are proposals only; the shell shows them and the user confirms.</summary>
    public event EventHandler<string>? AiSuggestRequested;

    /// <summary>The expansion to show beside the typed text before Enter runs it. Null when nothing matches yet.</summary>
    public event EventHandler<string?>? OverlayChanged;

    /// <summary>
    /// The style class of a modal in-window surface, such as a notice sheet (doc 101 section 6). While focus is inside an element with
    /// this class, or such an element shows on the window's overlay layer, the host stands aside, so keys typed at the modal never run
    /// mnemonics behind it. The same value as
    /// <c>Bazaar.Client.Motion.Avalonia.NoticeSheet.ModalClass</c>.
    /// </summary>
    public const string ModalClass = "bazaar-modal";

    /// <summary>The which-key list to show now, or null to hide it.</summary>
    public event EventHandler<WhichKeySheet?>? WhichKeyChanged;

    /// <summary>The which-key list shown now, or null.</summary>
    public WhichKeySheet? WhichKey { get; private set; }

    /// <summary>While true, keys pass by untouched (a modal screen such as the remap screen owns them).</summary>
    public bool Suspended { get; set; }

    /// <summary>
    /// Shows a command group as the which-key list now (the window menu, <c>w</c>): the commands of the session that
    /// <paramref name="member"/> picks. The list stays until the next key or Esc, like the list on <c>?</c>.
    /// </summary>
    public void ShowGroup(string title, Func<MnemonicAssignment, bool> member)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(member);
        CancelHint();
        SetWhichKey(Ex.WhichKey.ForGroup(title, _session.Effective.Where(member), _targets?.Keys.Leader ?? ' '));
    }

    /// <summary>The session this host routes keys through.</summary>
    public MnemonicSession Session => _session;

    public void Dispose()
    {
        _top.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _top.RemoveHandler(InputElement.KeyDownEvent, OnKeyDownBubbled);
        CancelHint();
        if (_targets is not null)
        {
            _targets.Regions.ActiveChanged -= OnActiveChanged;
            _targets.Regions.Activated -= OnActivated;
        }

        SetWhichKey(null);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Suspended || FocusInModal() || !MnemonicKeyMapper.TryMap(e.Key, e.KeySymbol, e.KeyModifiers, out var stroke))
        {
            return;
        }

        if (!TryApplyLeader(ref stroke))
        {
            return;
        }

        // client.clipboard_in_text_inputs off (doc 27, doc 100 section 3.1): in Insert mode the OS clipboard and undo keys do nothing in
        // text inputs. On (the default) they pass to the text box untouched.
        if (_targets is { Keys.ClipboardInTextInputs: false } && _session.Mode == InputMode.Insert && MnemonicKeySettings.IsClipboardKey(stroke)
            && _top.FocusManager?.GetFocusedElement() is TextBox)
        {
            e.Handled = true;
            return;
        }

        // Esc first closes the which-key list when nothing else is pending, so it never also clears the region.
        if (WhichKey is not null && stroke.Named == NamedKey.Escape && !stroke.HasChordModifier && _session.Typed.Length == 0 && _session.Mode == InputMode.Normal)
        {
            e.Handled = true;
            SetWhichKey(null);
            _targets?.StatusBar.ClearTransient();
            return;
        }

        // Pane keys (doc 100 section 3.3.1): with the panes region active and nothing pending, a key no motion, reserved key or mnemonic
        // uses (+ and - in the Constellation) goes to the showing pane before the router would call it a miss. Never a letter or digit.
        if (_session.Mode == InputMode.Normal && !_keysPending && _session.Typed.Length == 0 && stroke is { HasChordModifier: false, Character: char paneKey }
            && !char.IsLetterOrDigit(paneKey) && !char.IsWhiteSpace(paneKey) && !MnemonicTable.IsReservedFirstKey(paneKey)
            && !_session.Effective.Any(a => a.Mnemonic.StartsWith(paneKey))
            && _targets is { Regions: { Active: FocusRegion.Panes } regions }
            && regions.SelectableOf(FocusRegion.Panes) is ISelectableKeys paneKeys && paneKeys.TryHandleKey(paneKey))
        {
            e.Handled = true;
            return;
        }

        var step = _session.Handle(stroke, CurrentContext());
        _keysPending = step.Pending.Length > 0;
        if (_targets is not null)
        {
            MnemonicStatusFeed.Apply(_targets.StatusBar, step, _session.Effective, _targets.Keys.Leader);
        }

        UpdateWhichKey(step);
        if (step.Outcome == RouteOutcome.Passthrough)
        {
            _deferred = step.Action;
            _deferredFor = step.Action is null ? null : e;
            return;
        }

        e.Handled = true;
        OverlayChanged?.Invoke(this, step.Overlay);
        if (step.Speech is { } speech)
        {
            _announcer.Announce(speech, step.Priority);
        }

        if (step.AiSuggestFor is { } typed)
        {
            AiSuggestRequested?.Invoke(this, typed);
        }
        else if (step.Action is { } action)
        {
            RunAction(action);
        }
        else if (step.Outcome == RouteOutcome.Executed && step.CommandId is { } commandId)
        {
            CommandInvoked?.Invoke(this, commandId);
            CommandRun?.Invoke(this, new MnemonicCommand(commandId, step.Count, step.Typed));
        }
    }

    // A passthrough with an action (Enter: activate, Esc: clear the region) runs only when the focused control left the key alone.
    private void OnKeyDownBubbled(object? sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(_deferredFor, e))
        {
            return;
        }

        var action = _deferred;
        _deferred = null;
        _deferredFor = null;
        // With no region active, Enter and Esc have nothing to act on, so they stay unhandled for the window and its dialogs.
        if (!e.Handled && action is not null && (_targets is null || _targets.Regions.Active is not null))
        {
            e.Handled = true;
            RunAction(action);
        }
    }

    // The leader setting (doc 100 section 3.6): in Normal mode its key reads as the router's leader, and Space then passes through.
    private bool TryApplyLeader(ref KeyStroke stroke)
    {
        if (_targets is not { Keys.Leader: var leader } || leader == ' ' || _session.Mode != InputMode.Normal || stroke.HasChordModifier)
        {
            return true;
        }

        if (stroke.Character == leader)
        {
            stroke = KeyStroke.OfChar(' ', stroke.Modifiers);
            return true;
        }

        return stroke.Character != ' ';
    }

    private void RunAction(RouterAction action)
    {
        switch (action.Kind)
        {
            case RouterActionKind.FocusTextInput:
                // i is Insert mode in the chat draft (doc 100 section 3.1); a window with no chat draft focuses its first text input.
                if (ChatDraft() is not { } draft || !draft.FocusDraft())
                {
                    FirstTextInput()?.Focus();
                }

                return;
            case RouterActionKind.ReleaseTextFocus:
                _top.FocusManager?.Focus(null);
                return;
        }

        if (_targets is { } targets)
        {
            switch (action.Kind)
            {
                case RouterActionKind.MoveRegion:
                    targets.Regions.MoveRegion(action.Delta * Math.Max(action.Count, 1));
                    break;
                case RouterActionKind.MoveSelection:
                case RouterActionKind.SelectFirst:
                case RouterActionKind.SelectLast:
                case RouterActionKind.Activate:
                    InRegion(targets, action);
                    break;
                case RouterActionKind.NextTab:
                case RouterActionKind.PrevTab:
                    Tab(targets, action);
                    break;
                case RouterActionKind.ClearRegion:
                    targets.Regions.Clear();
                    break;
            }
        }

        ActionRaised?.Invoke(this, action);
    }

    // j, k, gg, G and Enter act on the active region's selectable. A count on gg or G picks that item (3gg is the third).
    private static void InRegion(MnemonicKeyTargets targets, RouterAction action)
    {
        var regions = targets.Regions;
        if (regions.Active is { } region && regions.SelectableOf(region) is not { } selectable)
        {
            if (action.Kind == RouterActionKind.Activate)
            {
                regions.Activate();
            }
            else
            {
                targets.StatusBar.Notice = $"Nothing to select in the {MnemonicKeyTargets.RegionName(region).ToLowerInvariant()} yet";
            }

            return;
        }

        var picked = regions.Active is { } active ? regions.SelectableOf(active) : null;
        switch (action.Kind)
        {
            case RouterActionKind.MoveSelection:
                regions.MoveSelection(action.Delta);
                break;
            case RouterActionKind.SelectFirst or RouterActionKind.SelectLast when action.Count > 0 && picked is { Count: > 0 }:
                picked.Select(Math.Min(action.Count, picked.Count) - 1);
                break;
            case RouterActionKind.SelectFirst:
                regions.SelectFirst();
                break;
            case RouterActionKind.SelectLast:
                regions.SelectLast();
                break;
            default:
                regions.Activate();
                break;
        }
    }

    // gt and gT step through the pane tabs with wrap; a count jumps to that tab (3gt is the third).
    private static void Tab(MnemonicKeyTargets targets, RouterAction action)
    {
        if (targets.TabRoot() is not { } root || LayoutRenderer.TabCount(root) == 0)
        {
            targets.StatusBar.Notice = "No tabs here";
            return;
        }

        if (action.Count > 0)
        {
            if (!LayoutRenderer.TrySelectTab(root, action.Count - 1))
            {
                targets.StatusBar.Notice = $"There is no tab {action.Count}; there are {LayoutRenderer.TabCount(root)}";
            }

            return;
        }

        LayoutRenderer.TryStepTab(root, action.Kind == RouterActionKind.NextTab ? 1 : -1);
    }

    // The which-key list: after the bare leader once the delay passes (never running anything), at once on ? or Space ?, updated while a
    // leader sequence stays pending, and gone on any other key.
    private void UpdateWhichKey(MnemonicStep step)
    {
        CancelHint();
        if (_targets is not { } targets)
        {
            return;
        }

        if (step.Action?.Kind == RouterActionKind.ShowWhichKey)
        {
            SetWhichKey(Ex.WhichKey.ForAll(_session.Effective, targets.Keys.PaletteText, targets.Keys.Leader));
            return;
        }

        var typed = _session.Typed;
        var leaderPending = step.Mode == InputMode.Normal
            && step.Outcome is RouteOutcome.LeaderPending or RouteOutcome.Pending
            && typed.Length > 0
            && typed[0] == ' ';
        if (!leaderPending)
        {
            SetWhichKey(null);
            return;
        }

        var sheet = Ex.WhichKey.ForPrefix(typed, step.Hints, _session.Effective, targets.Keys.Leader);
        if (WhichKey is not null || targets.Keys.HintDelay <= TimeSpan.Zero)
        {
            SetWhichKey(sheet);
            return;
        }

        var generation = ++_hintGeneration;
        _hintTimer = targets.Time.CreateTimer(
            _ => Dispatcher.UIThread.Post(() =>
            {
                if (generation == _hintGeneration && _session.Typed == typed)
                {
                    SetWhichKey(sheet);
                }
            }),
            null,
            targets.Keys.HintDelay,
            Timeout.InfiniteTimeSpan);
    }

    private void CancelHint()
    {
        _hintGeneration++;
        _hintTimer?.Dispose();
        _hintTimer = null;
    }

    private void SetWhichKey(WhichKeySheet? sheet)
    {
        if (WhichKey is null && sheet is null)
        {
            return;
        }

        WhichKey = sheet;
        WhichKeyChanged?.Invoke(this, sheet);
    }

    private void OnActiveChanged(object? sender, EventArgs e)
    {
        if (_targets is { } targets)
        {
            targets.StatusBar.Region = MnemonicKeyTargets.RegionName(targets.Regions.Active);
        }
    }

    // Enter in the rail opens that chat (the rail's selectable did) and moves the keyboard to the chat (doc 100 section 3.3).
    private void OnActivated(object? sender, FocusRegion region)
    {
        if (_targets is { } targets && region == FocusRegion.Rail && targets.Regions.SelectableOf(FocusRegion.Rail) is not null)
        {
            targets.Regions.Focus(FocusRegion.Chat);
        }
    }

    private RouterContext CurrentContext()
    {
        var focused = _top.FocusManager?.GetFocusedElement();
        return new RouterContext(
            TextInputFocused: focused is TextBox,
            HasFocusableTextInput: ChatDraft() is not null || FirstTextInput() is not null,
            ImeComposing: false);
    }

    // A modal owns the keys while focus is inside it, and also while it shows on the overlay layer with the focus left outside (a
    // notice sheet never takes the focus itself, doc 45).
    private bool FocusInModal() =>
        (_top.FocusManager?.GetFocusedElement() is Visual focused
            && focused.GetSelfAndVisualAncestors().OfType<StyledElement>().Any(v => v.Classes.Contains(ModalClass)))
        || (Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(_top) is { } layer
            && layer.Children.Any(c => c.IsVisible && c.Classes.Contains(ModalClass)));

    // The shown chat draft: the first visible draft host in the window (the chat column's view).
    private IDraftHost? ChatDraft() =>
        _top.GetVisualDescendants().OfType<IDraftHost>().FirstOrDefault(host => (host is not Visual visual || visual.IsEffectivelyVisible) && host.CanFocusDraft);

    private TextBox? FirstTextInput() =>
        _top.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && t.IsEffectivelyEnabled);
}
