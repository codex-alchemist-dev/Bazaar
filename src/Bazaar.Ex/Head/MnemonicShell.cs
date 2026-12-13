using Avalonia.Controls;
using Bazaar.Client.Input;

namespace Bazaar.Ex.Head;

/// <summary>
/// The one object a head creates to get keyboard mnemonics: it joins the <see cref="MnemonicRuntime"/> to the window through a
/// <see cref="MnemonicHost"/> and drives the palette from the router's palette actions. When the runtime changes (a remap or reset),
/// the shell rebuilds the host on the new session, so a remap takes effect on the next key. A command chosen by mnemonic or from the
/// palette is reported through <see cref="CommandInvoked"/>; the shell never decides what a command does. The exceptions are the remap
/// command, which the shell reports as <see cref="RemapRequested"/> so the head can open the remap screen from a mnemonic or from the
/// palette in the same way, and, when the head gave <see cref="MnemonicKeyTargets"/>, the rail commands of doc 100 section 3.5
/// (<c>ngc1</c>, <c>topgc</c>, <c>unread</c>), which the shell carries out on the rail itself.
/// </summary>
public sealed class MnemonicShell : IDisposable
{
    private readonly TopLevel _top;
    private readonly MnemonicRuntime _runtime;
    private readonly IMnemonicAnnouncer _announcer;
    private readonly MnemonicPaletteController _palette;
    private readonly MnemonicKeyTargets? _targets;
    private readonly MnemonicLayer? _layer;
    private readonly MnemonicNavigation? _navigation;
    private MnemonicHost? _host;
    private bool _suspended;

    public MnemonicShell(
        TopLevel top,
        MnemonicRuntime runtime,
        IMnemonicAnnouncer announcer,
        Action<MnemonicPaletteView> showPalette,
        Action<MnemonicPaletteView> hidePalette,
        MnemonicKeyTargets? targets = null,
        MnemonicLayer? layer = null)
    {
        _top = top ?? throw new ArgumentNullException(nameof(top));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _announcer = announcer ?? throw new ArgumentNullException(nameof(announcer));
        ArgumentNullException.ThrowIfNull(showPalette);
        ArgumentNullException.ThrowIfNull(hidePalette);
        _targets = targets;
        _layer = layer;
        _navigation = targets is null ? null : new MnemonicNavigation(targets);

        _palette = new MnemonicPaletteController(() => _runtime.Rows, showPalette, hidePalette);
        _palette.CommandChosen += (_, id) => Route(new MnemonicCommand(id, 0, MnemonicOf(id)));
        _palette.Closed += (_, _) => OnPaletteClosed();
        _runtime.Changed += OnRuntimeChanged;
        Attach();
    }

    /// <summary>A command was chosen by mnemonic and Enter, or from the palette.</summary>
    public event EventHandler<string>? CommandInvoked;

    /// <summary>The same command as <see cref="CommandInvoked"/>, with the count typed before it and the text that ran it.</summary>
    public event EventHandler<MnemonicCommand>? CommandRequested;

    /// <summary>The remap command was chosen by mnemonic or from the palette. The head opens <see cref="MnemonicRemapScreen"/>.</summary>
    public event EventHandler? RemapRequested;

    /// <summary>Shift+Enter asked for AI suggestions for the typed text. Proposals only; the user confirms each one.</summary>
    public event EventHandler<string>? AiSuggestRequested;

    /// <summary>The expansion to show beside the typed text before Enter runs it. Null when nothing matches yet.</summary>
    public event EventHandler<string?>? OverlayChanged;

    /// <summary>True while the palette is open.</summary>
    public bool IsPaletteOpen => _palette.IsOpen;

    /// <summary>The open palette view, or null.</summary>
    public MnemonicPaletteView? Palette => _palette.View;

    /// <summary>The which-key list shown now, or null.</summary>
    public WhichKeySheet? WhichKey => _host?.WhichKey;

    /// <summary>The mode the router is in now.</summary>
    public InputMode Mode => _runtime.Session?.Mode ?? InputMode.Normal;

    /// <summary>True when mnemonics are active. False only when the default mnemonics did not resolve.</summary>
    public bool IsActive => _host is not null;

    /// <summary>While true, keys pass by untouched, for a modal screen in the window (the remap screen).</summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            _suspended = value;
            if (_host is not null)
            {
                _host.Suspended = value;
            }
        }
    }

    /// <summary>Closes the palette if it is open; the router returns to Normal mode.</summary>
    public void ClosePalette() => _palette.Close();

    /// <summary>
    /// Runs <paramref name="typed"/> as if the person typed it and pressed Enter: the command it names goes the same way as a typed one
    /// (the rail commands carried out here, the rest raised through <see cref="CommandRequested"/> for the head, which shows a notice when
    /// nothing runs it, doc 100 section 3.5). Returns false, and runs nothing, when no command has that key sequence now (a remap moved
    /// it, or no module contributed it); the caller decides what to say. A dashboard row runs the key it shows this way (doc 100
    /// section 4).
    /// </summary>
    public bool RunMnemonic(string typed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typed);
        var row = _runtime.Rows.FirstOrDefault(r => string.Equals(r.Mnemonic, typed, StringComparison.Ordinal));
        if (row is null)
        {
            return false;
        }

        Route(new MnemonicCommand(row.CommandId, 0, typed));
        return true;
    }

    public void Dispose()
    {
        _runtime.Changed -= OnRuntimeChanged;
        _palette.Close();
        Detach();
    }

    private void OnRuntimeChanged(object? sender, EventArgs e)
    {
        Detach();
        Attach();
    }

    private void Attach()
    {
        if (_runtime.Session is not { } session)
        {
            return;
        }

        var host = new MnemonicHost(_top, session, _announcer, _targets) { Suspended = _suspended };
        host.CommandRun += (_, command) => Route(command);
        host.AiSuggestRequested += (_, typed) => AiSuggestRequested?.Invoke(this, typed);
        host.OverlayChanged += (_, overlay) => OverlayChanged?.Invoke(this, overlay);
        host.ActionRaised += (_, action) => _palette.Handle(action);
        host.WhichKeyChanged += (_, sheet) => ShowWhichKey(sheet);
        _host = host;
    }

    private void ShowWhichKey(WhichKeySheet? sheet)
    {
        if (_layer is null)
        {
            return;
        }

        if (sheet is null)
        {
            _layer.HideWhichKey();
        }
        else
        {
            _layer.ShowWhichKey(new WhichKeyView(sheet));
        }
    }

    // However the palette closed, the router is back in Normal with nothing focused and the bar shows it (doc 100 section 3.1).
    private void OnPaletteClosed()
    {
        _runtime.Session?.ReturnToNormal();
        if (_top.FocusManager?.GetFocusedElement() is TextBox)
        {
            _top.FocusManager.Focus(null);
        }

        if (_targets is { } targets)
        {
            targets.StatusBar.Mode = MnemonicStatusFeed.ModeName(InputMode.Normal);
            targets.StatusBar.Hints = Bazaar.Client.Shell.StatusBarModel.DefaultHints;
        }
    }

    private void Route(MnemonicCommand command)
    {
        if (command.CommandId == NavigationDefaults.RemapCommandId)
        {
            RemapRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_navigation is not null && _navigation.TryRun(command.CommandId, command.Count, out var followUp))
        {
            // The rail did the work; the head still hears of it so the chat comes into view. A follow-up (the Dashboard for unread
            // with nothing unread) replaces the command.
            Raise(followUp is null ? command with { Navigated = true } : new MnemonicCommand(followUp, 0, MnemonicOf(followUp)));
            return;
        }

        Raise(command);
    }

    private void Raise(MnemonicCommand command)
    {
        CommandInvoked?.Invoke(this, command.CommandId);
        CommandRequested?.Invoke(this, command);
    }

    // The primary mnemonic of a command, for a notice about a command picked in the palette.
    private string MnemonicOf(string commandId) =>
        _runtime.Rows.FirstOrDefault(row => row.CommandId == commandId && !row.Alias)?.Mnemonic
        ?? _runtime.Rows.FirstOrDefault(row => row.CommandId == commandId)?.Mnemonic
        ?? commandId;

    private void Detach()
    {
        _host?.Dispose();
        _host = null;
    }
}
