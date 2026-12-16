using Avalonia.Controls;
using Bazaar.Client.Input;
using Bazaar.Contracts.Modules;

namespace Bazaar.Ex.Head;

/// <summary>
/// Joins the <see cref="MnemonicRuntime"/>, the <see cref="MnemonicShell"/> and the <see cref="MnemonicRemapScreen"/> for one head.
/// The head supplies the window, the override store, the announcer, and where overlays appear (show and hide). The host opens the
/// remap screen when the shell asks for it, and saves each accepted change through the runtime, which rebuilds the session so the
/// change applies to the next key.
/// </summary>
public sealed class MnemonicHeadHost : IDisposable
{
    private readonly IReadOnlyList<KeyStroke> _paletteKeys;
    private readonly MnemonicRuntime _runtime;
    private readonly MnemonicShell _shell;
    private readonly Action<Control> _show;
    private readonly Action<Control> _hide;
    private readonly bool _actorIsOwner;
    private readonly ClientCommandDispatcher? _dispatcher;
    private readonly IMnemonicAnnouncer _announcer;
    private readonly Action<string> _log;
    private MnemonicRemapScreen? _remap;
    private MnemonicConflictChooser? _chooser;

    private MnemonicHeadHost(
        MnemonicRuntime runtime,
        MnemonicShell shell,
        Action<Control> show,
        Action<Control> hide,
        bool actorIsOwner,
        ClientCommandDispatcher? dispatcher,
        IMnemonicAnnouncer announcer,
        Action<string>? log,
        IReadOnlyList<KeyStroke> paletteKeys,
        MnemonicKeyTargets? targets,
        MnemonicLayer? layer)
    {
        _paletteKeys = paletteKeys;
        Targets = targets;
        Layer = layer;
        _dispatcher = dispatcher;
        _announcer = announcer;
        _log = log ?? (_ => { });
        _runtime = runtime;
        _shell = shell;
        _show = show;
        _hide = hide;
        _actorIsOwner = actorIsOwner;
        _shell.RemapRequested += (_, _) => OpenRemap();
        _shell.ConflictChoiceRequested += (_, request) => OpenChooser(request);
        if (dispatcher is not null)
        {
            _shell.CommandRequested += OnCommandRequested;
        }

        if (layer is not null)
        {
            layer.ScrimPressed += (_, _) =>
            {
                CloseChooser();
                CloseRemap();
                _shell.ClosePalette();
            };
        }
    }

    /// <summary>The shell parts the keys drive (regions, status bar, tabs, rail), or null when the head gave none.</summary>
    public MnemonicKeyTargets? Targets { get; }

    /// <summary>The in-window layer the palette, the remap screen and the which-key list appear in, or null for a head's own placement.</summary>
    public MnemonicLayer? Layer { get; }

    /// <summary>The runtime holding the person's current mnemonic document.</summary>
    public MnemonicRuntime Runtime => _runtime;

    /// <summary>The shell that reads keys and runs commands.</summary>
    public MnemonicShell Shell => _shell;

    /// <summary>The last remap that the runtime refused or could not save, or null when none has failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>Starts mnemonics on <paramref name="top"/>. Overlays appear through <paramref name="show"/> and leave through <paramref name="hide"/>.</summary>
    public static Task<MnemonicHeadHost> StartAsync(
        TopLevel top,
        IMnemonicOverrideStore store,
        IMnemonicAnnouncer announcer,
        Action<Control> show,
        Action<Control> hide,
        bool actorIsOwner = false,
        IEnumerable<ClientCommandContribution>? moduleCommands = null,
        ClientCommandDispatcher? dispatcher = null,
        Action<string>? log = null,
        CancellationToken ct = default) =>
        StartCoreAsync(top, store, announcer, show, hide, actorIsOwner, moduleCommands, dispatcher, log, targets: null, layer: null, ct);

    /// <summary>
    /// Starts mnemonics on <paramref name="top"/> with the keys driving <paramref name="targets"/> (regions, status bar, tabs, rail).
    /// The which-key list opens in <paramref name="layer"/> when one is given.
    /// </summary>
    public static Task<MnemonicHeadHost> StartAsync(
        TopLevel top,
        IMnemonicOverrideStore store,
        IMnemonicAnnouncer announcer,
        Action<Control> show,
        Action<Control> hide,
        MnemonicKeyTargets targets,
        MnemonicLayer? layer = null,
        bool actorIsOwner = false,
        IEnumerable<ClientCommandContribution>? moduleCommands = null,
        ClientCommandDispatcher? dispatcher = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return StartCoreAsync(top, store, announcer, show, hide, actorIsOwner, moduleCommands, dispatcher, log, targets, layer, ct);
    }

    private static async Task<MnemonicHeadHost> StartCoreAsync(
        TopLevel top,
        IMnemonicOverrideStore store,
        IMnemonicAnnouncer announcer,
        Action<Control> show,
        Action<Control> hide,
        bool actorIsOwner,
        IEnumerable<ClientCommandContribution>? moduleCommands,
        ClientCommandDispatcher? dispatcher,
        Action<string>? log,
        MnemonicKeyTargets? targets,
        MnemonicLayer? layer,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(top);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(announcer);
        ArgumentNullException.ThrowIfNull(show);
        ArgumentNullException.ThrowIfNull(hide);

        var keys = targets?.Keys ?? MnemonicKeyOptions.Default;
        foreach (var warning in keys.Warnings)
        {
            log?.Invoke($"Bazaar: {warning}");
        }

        var defaults = MnemonicHeadSetup.Defaults(moduleCommands ?? []);
        var assignments = defaults.Assignments;
        foreach (var notice in defaults.Notices)
        {
            log?.Invoke($"Bazaar: {notice.Message}");
        }

        var fitted = PaletteKeysThatFit(keys, assignments, actorIsOwner, log);
        if (!ReferenceEquals(fitted, keys))
        {
            keys = fitted;
            targets = targets is null ? null : new MnemonicKeyTargets(targets.Regions, targets.StatusBar)
            {
                TabRoot = targets.TabRoot,
                ChatRail = targets.ChatRail,
                Keys = fitted,
                Time = targets.Time,
                Catalog = targets.Catalog,
                VisualSettings = targets.VisualSettings,
                IdePaneKind = targets.IdePaneKind,
            };
        }
        var runtime = await MnemonicRuntime.CreateAsync(
            assignments,
            store,
            keys.PaletteKeys,
            new MnemonicNoticeLog(message => log?.Invoke($"Bazaar: {message}")),
            actorIsOwner,
            ct: ct).ConfigureAwait(true);
        if (runtime.Warning is { } warningText)
        {
            log?.Invoke($"Bazaar: {warningText}");
        }

        if (targets is not null && DroppedDefaultsNotice(defaults.Notices, runtime.Notices) is { } dropped)
        {
            targets.StatusBar.Notice = dropped;
        }

        // A conflict a later-installed module brought is told once, and points to the palette, where the person chooses (doc 41
        // principle 6). It takes the status line over a dropped-default notice, which the log keeps.
        if (targets is not null && ConflictNotice(runtime.NewConflicts, WhichKey.KeyLabel(keys.PaletteText, keys.Leader)) is { } shared)
        {
            targets.StatusBar.Notice = shared;
            announcer.Announce(shared, AnnouncePriority.Polite);
            try
            {
                await runtime.MarkConflictsNoticedAsync(ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Bazaar: the mnemonic conflicts shown could not be recorded as seen ({ex.Message}); they show again next start.");
            }
        }

        var shell = new MnemonicShell(
            top,
            runtime,
            announcer,
            view =>
            {
                show(view);
                view.FocusQuery();
            },
            view => hide(view),
            targets,
            layer);
        return new MnemonicHeadHost(runtime, shell, show, hide, actorIsOwner, dispatcher, announcer, log, keys.PaletteKeys, targets, layer);
    }

    /// <summary>
    /// Starts mnemonics on a head window (doc 100 section 3). The person's overrides live in <paramref name="overridesPath"/>. The palette,
    /// the remap screen and the which-key list open inside <paramref name="window"/>, in a <see cref="MnemonicLayer"/> over its content.
    /// The keys drive <paramref name="targets"/> (regions, status bar, tabs, rail); a head that gives none gets a region map and status
    /// bar of its own, read through <see cref="Targets"/>. Heads call this once the window is opened. When <paramref name="dispatcher"/>
    /// is given, each command the shell reports is carried out through it; a command nobody handles shows a notice in the status bar,
    /// and every notice goes to <paramref name="log"/> and the announcer.
    /// </summary>
    public static Task<MnemonicHeadHost> AttachAsync(
        Window window,
        string overridesPath,
        IEnumerable<ClientCommandContribution>? moduleCommands = null,
        ClientCommandDispatcher? dispatcher = null,
        Action<string>? log = null,
        CancellationToken ct = default) =>
        AttachCoreAsync(window, overridesPath, moduleCommands, dispatcher, log, targets: null, ct);

    /// <summary>
    /// Starts mnemonics on a head window as <see cref="AttachAsync(Window, string, IEnumerable{ClientCommandContribution}?, ClientCommandDispatcher?, Action{string}?, CancellationToken)"/>
    /// does, with the keys driving the head's own <paramref name="targets"/>.
    /// </summary>
    public static Task<MnemonicHeadHost> AttachAsync(
        Window window,
        string overridesPath,
        MnemonicKeyTargets targets,
        IEnumerable<ClientCommandContribution>? moduleCommands = null,
        ClientCommandDispatcher? dispatcher = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return AttachCoreAsync(window, overridesPath, moduleCommands, dispatcher, log, targets, ct);
    }

    /// <summary>
    /// The status bar line for mnemonics that did not load (doc 100 section 3.3: load-time validation fails a mnemonic that begins with a
    /// reserved key; doc 41 principle 5: a module cannot take a core mnemonic), or null when every one loaded. The commands stay in the
    /// palette and on the remap screen, so the person can give them another mnemonic. The tests fail the build for a shipped default, so
    /// this shows for a module from outside the build or for a person's own remap saved before the key was reserved.
    /// </summary>
    public static string? DroppedDefaultsNotice(IReadOnlyList<MnemonicNotice> shell, IReadOnlyList<MnemonicNotice> resolved)
    {
        var dropped = shell.Where(n => n.Key.EndsWith("|core", StringComparison.Ordinal))
            .Concat(resolved.Where(n => n.Key.EndsWith("|reserved", StringComparison.Ordinal)))
            .Select(n => n.Key.Split('|')[1])
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return dropped.Count switch
        {
            0 => null,
            1 => $"The mnemonic {dropped[0]} could not load; type remap to give its command another",
            _ => $"{dropped.Count} mnemonics could not load ({string.Join(", ", dropped.Take(3))}); type remap to give their commands others",
        };
    }

    /// <summary>
    /// The status bar line for mnemonic conflicts the person has not been told about (doc 41 principle 6), or null when there are none. It
    /// names the commands of a single conflict, and points to the palette (opened with <paramref name="paletteKeys"/>), where each
    /// conflict's rows offer the choice.
    /// </summary>
    public static string? ConflictNotice(IReadOnlyList<MnemonicConflict> conflicts, string paletteKeys)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        ArgumentNullException.ThrowIfNull(paletteKeys);
        var keys = conflicts.Select(c => c.Mnemonic).Distinct(StringComparer.Ordinal).ToList();
        return keys.Count switch
        {
            0 => null,
            1 when conflicts.Count == 1 => $"{conflicts[0].Holder.Title} and {conflicts[0].Challenger.Title} share the key {WhichKey.Typable(keys[0])}; open the palette with {paletteKeys} to choose which keeps it",
            1 => $"{conflicts.Count + 1} commands share the key {WhichKey.Typable(keys[0])}; open the palette with {paletteKeys} to choose which keeps it",
            _ => $"{keys.Count} keys are shared by more than one command; open the palette with {paletteKeys} to choose which keeps each",
        };
    }

    // A palette key from the settings that the key table cannot hold next to the commands (it equals or clashes with a mnemonic) is
    // refused like any other bad setting: the default applies, with a warning, so the mnemonics stay on.
    private static MnemonicKeyOptions PaletteKeysThatFit(MnemonicKeyOptions keys, IReadOnlyList<MnemonicAssignment> assignments, bool actorIsOwner, Action<string>? log)
    {
        var defaults = MnemonicKeyOptions.Default;
        if (keys.PaletteText == defaults.PaletteText)
        {
            return keys;
        }

        var resolution = MnemonicResolver.Resolve(assignments, actorIsOwner);
        if (!resolution.IsValid || resolution.BuildTable(keys.PaletteKeys) is not null)
        {
            return keys;
        }

        log?.Invoke($"Bazaar: {MnemonicKeySettings.PaletteKey} '{WhichKey.KeyLabel(keys.PaletteText)}' clashes with a command's mnemonic; the palette opens with {MnemonicKeySettings.DefaultPalette}.");
        return keys with { PaletteKeys = defaults.PaletteKeys };
    }

    private static Task<MnemonicHeadHost> AttachCoreAsync(
        Window window,
        string overridesPath,
        IEnumerable<ClientCommandContribution>? moduleCommands,
        ClientCommandDispatcher? dispatcher,
        Action<string>? log,
        MnemonicKeyTargets? targets,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentException.ThrowIfNullOrWhiteSpace(overridesPath);

        var layer = MnemonicLayer.Install(window);
        targets ??= new MnemonicKeyTargets(new Bazaar.Client.Focus.RegionMap(), new Bazaar.Client.Shell.StatusBarModel());
        return StartCoreAsync(
            window,
            new FileMnemonicOverrideStore(overridesPath),
            layer.LiveRegion,
            content => layer.ShowSheet(content, framed: content is not (MnemonicPaletteView or MnemonicConflictChooser)),
            layer.HideSheet,
            actorIsOwner: false,
            moduleCommands,
            dispatcher,
            log,
            targets,
            layer,
            ct);
    }

    private async void OnCommandRequested(object? sender, MnemonicCommand command)
    {
        var commandId = command.CommandId;
        try
        {
            var result = await _dispatcher!.DispatchAsync(commandId).ConfigureAwait(true);
            if (!result.Handled && command.Navigated)
            {
                // The rail already opened the chat; a head with no pane for it has nothing to add.
                return;
            }

            if (!result.Handled && Targets is { } targets)
            {
                targets.StatusBar.Notice = MnemonicStatusFeed.NoHandler(WhichKey.KeyLabel(command.Typed));
            }

            if (result.Notice is { } notice)
            {
                _log($"Command {commandId}: {notice}");
                _announcer.Announce(notice, AnnouncePriority.Assertive);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log($"Command {commandId} failed: {ex.Message}");
        }
    }

    /// <summary>The remap screen while it is open, or null.</summary>
    public MnemonicRemapScreen? RemapScreen => _remap;

    /// <summary>The choose step of a mnemonic conflict while it is open, or null.</summary>
    public MnemonicConflictChooser? Chooser => _chooser;

    /// <summary>
    /// Opens the remap screen. Does nothing when it is already open. With <paramref name="commandId"/>, the screen opens on that command
    /// with the keyboard in its new-key input and <paramref name="prompt"/> in its status line, as after a conflict choice.
    /// </summary>
    public void OpenRemap(string? commandId = null, string? prompt = null)
    {
        if (_remap is not null)
        {
            return;
        }

        var screen = new MnemonicRemapScreen(_runtime.Defaults, _runtime.Document, _paletteKeys, _actorIsOwner);
        screen.DocumentChanged += (_, next) => _ = ApplyAsync(_runtime.Document, next, CancellationToken.None);
        screen.Closed += (_, _) => CloseRemap();
        _remap = screen;
        _shell.ClosePalette();
        _shell.Suspended = true;
        _show(screen);
        if (commandId is null || !screen.Prompt(commandId, prompt ?? string.Empty))
        {
            screen.FocusList();
        }
    }

    /// <summary>
    /// Opens the choose step for a mnemonic conflict (doc 41 principle 6): the person picks which command keeps the shared key. The
    /// choice is saved as a remap; then the remap screen opens on a command that lost its only key, so it can get a new one.
    /// </summary>
    public void OpenChooser(MnemonicConflictRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_chooser is not null || _remap is not null)
        {
            return;
        }

        var chooser = new MnemonicConflictChooser(request);
        chooser.Chosen += (_, keeper) => _ = KeepAsync(request, keeper, CancellationToken.None);
        chooser.Cancelled += (_, _) => CloseChooser();
        _chooser = chooser;
        _shell.ClosePalette();
        _shell.Suspended = true;
        _show(chooser);
        chooser.FocusSheet();
    }

    /// <summary>Closes the choose step if it is open; the holder keeps the key and the palette still shows the conflict.</summary>
    public void CloseChooser()
    {
        if (_chooser is null)
        {
            return;
        }

        var chooser = _chooser;
        _chooser = null;
        _shell.Suspended = false;
        _hide(chooser);
    }

    /// <summary>Saves the person's choice in <paramref name="request"/> and offers the remap screen to the command that lost its only key.</summary>
    internal async Task KeepAsync(MnemonicConflictRequest request, string keeperId, CancellationToken ct)
    {
        CloseChooser();
        MnemonicRemapResult result;
        try
        {
            result = await _runtime.ChooseAsync(request.Mnemonic, keeperId, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = MnemonicRemapResult.Reject(_runtime.Document, $"Your choice could not be saved ({ex.Message}). Nothing changed; try again from the palette.");
        }

        var key = WhichKey.Typable(request.Mnemonic);
        if (!result.Accepted)
        {
            LastError = result.Reason;
            Notify(result.Reason ?? $"The choice for {key} did not apply. Nothing changed; try again from the palette.");
            return;
        }

        LastError = null;
        var keeper = request.Parties.FirstOrDefault(p => p.CommandId == keeperId)?.Title ?? keeperId;
        var effective = _runtime.Session?.Effective ?? [];
        var keyless = request.Parties.Where(p => p.CommandId != keeperId && !effective.Any(a => a.CommandId == p.CommandId)).ToList();
        Notify($"{keeper} keeps {key}");
        if (keyless.Count == 0)
        {
            return;
        }

        // The remap screen opens on the first command that lost its only key; the prompt names any others, which the list also shows.
        var prompt = $"{keeper} keeps {key}. Type a new key for {keyless[0].Title}, or press Esc to leave it without one.";
        if (keyless.Count > 1)
        {
            prompt += $" {string.Join(" and ", keyless.Skip(1).Select(p => p.Title))} also {(keyless.Count == 2 ? "has" : "have")} no key now.";
        }

        OpenRemap(keyless[0].CommandId, prompt);
    }

    private void Notify(string message)
    {
        if (Targets is { } targets)
        {
            targets.StatusBar.Notice = message;
        }

        _announcer.Announce(message, AnnouncePriority.Polite);
    }

    /// <summary>Closes the remap screen if it is open.</summary>
    public void CloseRemap()
    {
        if (_remap is null)
        {
            return;
        }

        var screen = _remap;
        _remap = null;
        _shell.Suspended = false;
        _hide(screen);
    }

    /// <summary>Brings the runtime to <paramref name="next"/> by remapping or resetting each command that differs.</summary>
    internal async Task ApplyAsync(MnemonicOverrideDocument previous, MnemonicOverrideDocument next, CancellationToken ct)
    {
        // The screen remaps primary mnemonics; a reset drops every remap of a command, an alias kept in a conflict included, while moving
        // a primary back to its default drops only that remap.
        var before = previous.Overrides.Where(o => !o.Alias).ToDictionary(o => o.CommandId, o => o.Mnemonic, StringComparer.Ordinal);
        var after = next.Overrides.Where(o => !o.Alias).ToDictionary(o => o.CommandId, o => o.Mnemonic, StringComparer.Ordinal);
        var kept = next.Overrides.Select(o => o.CommandId).ToHashSet(StringComparer.Ordinal);

        foreach (var commandId in previous.Overrides.Select(o => o.CommandId).Distinct(StringComparer.Ordinal).Where(id => !kept.Contains(id)).ToList())
        {
            var reset = await _runtime.ResetAsync(commandId, ct).ConfigureAwait(true);
            LastError = reset.Accepted ? null : reset.Reason;
        }

        // A primary remap the person moved back to its default is gone from the screen's document, but the command may keep an alias it was
        // chosen to hold in a conflict: drop only the primary remap, so the alias stays.
        foreach (var commandId in before.Keys.Where(id => !after.ContainsKey(id) && kept.Contains(id)).ToList())
        {
            var reset = await _runtime.ResetPrimaryAsync(commandId, ct).ConfigureAwait(true);
            LastError = reset.Accepted ? null : reset.Reason;
        }

        foreach (var (commandId, mnemonic) in after)
        {
            if (before.TryGetValue(commandId, out var old) && old == mnemonic)
            {
                continue;
            }

            var remap = await _runtime.RemapAsync(commandId, mnemonic, ct).ConfigureAwait(true);
            LastError = remap.Accepted ? null : remap.Reason;
        }
    }

    public void Dispose()
    {
        CloseChooser();
        CloseRemap();
        _shell.Dispose();
    }
}
