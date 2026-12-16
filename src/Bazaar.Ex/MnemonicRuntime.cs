using Bazaar.Client.Input;

namespace Bazaar.Ex;

/// <summary>
/// The live mnemonic state for one person on one device: the defaults, the saved remaps, the resolved assignments and the
/// session the router reads. It loads the saved remaps once, applies remaps and resets through <see cref="MnemonicRemapper"/>,
/// saves each accepted change and rebuilds the session. A saved file that no longer resolves cleanly (a module was removed, or
/// the file was edited by hand) is ignored with a warning, so the defaults always stay reachable.
/// </summary>
public sealed class MnemonicRuntime
{
    private IReadOnlyList<MnemonicAssignment> _defaults;
    private bool _fileLoaded;
    private readonly IMnemonicOverrideStore _store;
    private readonly IReadOnlyList<KeyStroke> _paletteKeys;
    private readonly MnemonicNoticeLog _log;
    private readonly bool _actorIsOwner;
    private readonly MnemonicOptions _options;
    private readonly IReadOnlyDictionary<string, string> _titles;

    private MnemonicRuntime(
        IReadOnlyList<MnemonicAssignment> defaults,
        IMnemonicOverrideStore store,
        IReadOnlyList<KeyStroke> paletteKeys,
        MnemonicNoticeLog log,
        bool actorIsOwner,
        MnemonicOptions options)
    {
        _options = options;
        _defaults = defaults;
        _store = store;
        _paletteKeys = paletteKeys;
        _log = log;
        _actorIsOwner = actorIsOwner;
        _titles = defaults
            .GroupBy(a => a.CommandId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Title, StringComparer.Ordinal);
        Document = MnemonicOverrideDocument.Empty;
        Rows = [];
    }

    /// <summary>Raised after an accepted remap or reset has been saved and the session rebuilt.</summary>
    public event EventHandler? Changed;

    /// <summary>The session the router reads. Null only when the defaults themselves do not resolve.</summary>
    public MnemonicSession? Session { get; private set; }

    /// <summary>The rows the palette and the mnemonic list show.</summary>
    public IReadOnlyList<MnemonicListRow> Rows { get; private set; }

    /// <summary>The remaps now in force.</summary>
    public MnemonicOverrideDocument Document { get; private set; }

    /// <summary>
    /// The assignments the last resolution dropped, with why (a reserved first key, a clash with a higher scope). A head shows the
    /// dropped shipped defaults in its status bar (doc 100 section 3.3), so a default that cannot load is visible, not only logged.
    /// </summary>
    public IReadOnlyList<MnemonicNotice> Notices { get; private set; } = [];

    /// <summary>A problem found while loading, such as an unreadable file or remaps that no longer resolve. Null when none.</summary>
    public string? Warning { get; private set; }

    /// <summary>The defaults this runtime resolves the person's remaps against (every tier but the person's).</summary>
    public IReadOnlyList<MnemonicAssignment> Defaults => _defaults;

    /// <summary>
    /// The default mnemonics two commands share now and the person has not chosen between (doc 41 principle 6). The holder of each keeps
    /// the mnemonic until the person chooses through <see cref="ChooseAsync"/>; the palette shows each one.
    /// </summary>
    public IReadOnlyList<MnemonicConflict> Conflicts { get; private set; } = [];

    /// <summary>The conflicts in <see cref="Conflicts"/> the status bar has not told this person about yet (see <see cref="MarkConflictsNoticedAsync"/>).</summary>
    public IReadOnlyList<MnemonicConflict> NewConflicts =>
        [.. Conflicts.Where(c => Document.NoticedConflicts?.Contains(c.Key, StringComparer.Ordinal) != true)];

    /// <summary>Loads the saved remaps and builds the first session.</summary>
    public static async Task<MnemonicRuntime> CreateAsync(
        IEnumerable<MnemonicAssignment> defaults,
        IMnemonicOverrideStore store,
        IEnumerable<KeyStroke> paletteKeys,
        MnemonicNoticeLog log,
        bool actorIsOwner = false,
        MnemonicOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(paletteKeys);
        ArgumentNullException.ThrowIfNull(log);

        var runtime = new MnemonicRuntime(
            defaults.Where(a => a.Tier != MnemonicTier.Person).ToList(),
            store,
            paletteKeys.ToList(),
            log,
            actorIsOwner,
            options ?? MnemonicOptions.Default);

        var load = await store.LoadAsync(ct).ConfigureAwait(false);
        runtime.Warning = load.Warning;
        runtime._defaults = HoldersFirst(runtime._defaults, load.Document.NoticedConflicts);
        runtime._fileLoaded = load.Warning is null;
        if (!runtime.TryApply(load.Document))
        {
            runtime.Warning ??= "Saved mnemonic remaps no longer resolve and were ignored.";
            runtime._fileLoaded = false;
            if (!runtime.TryApply(MnemonicOverrideDocument.Empty))
            {
                runtime.Warning = "The default mnemonics do not resolve; keyboard mnemonics are off.";
            }
        }

        return runtime;
    }

    /// <summary>Remaps one command for this person, saves it and rebuilds the session. A refused remap changes nothing.</summary>
    public async Task<MnemonicRemapResult> RemapAsync(string commandId, string mnemonic, CancellationToken ct = default)
    {
        var result = MnemonicRemapper.TryRemap(_defaults, Document, commandId, mnemonic, _paletteKeys, _actorIsOwner);
        return await CommitAsync(result, ct).ConfigureAwait(false);
    }

    /// <summary>Drops this person's remap of one command, saves it and rebuilds the session.</summary>
    public async Task<MnemonicRemapResult> ResetAsync(string commandId, CancellationToken ct = default) =>
        await CommitAsync(MnemonicRemapper.Reset(Document, commandId), ct).ConfigureAwait(false);

    /// <summary>Drops this person's primary remap of one command and keeps any alias they chose it to keep, then saves and rebuilds the session.</summary>
    public async Task<MnemonicRemapResult> ResetPrimaryAsync(string commandId, CancellationToken ct = default) =>
        await CommitAsync(MnemonicRemapper.ResetPrimary(Document, commandId), ct).ConfigureAwait(false);

    /// <summary>
    /// The person's choice in a conflict: <paramref name="keeperCommandId"/> keeps <paramref name="mnemonic"/>. The choice is saved as a
    /// remap (<see cref="MnemonicRemapper.Keep"/>), so it holds after a restart, and the session is rebuilt.
    /// </summary>
    public async Task<MnemonicRemapResult> ChooseAsync(string mnemonic, string keeperCommandId, CancellationToken ct = default)
    {
        var result = MnemonicRemapper.Keep(_defaults, Document, mnemonic, keeperCommandId, _paletteKeys, _actorIsOwner);
        return await CommitAsync(result, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Records that the status bar told the person about every conflict in <see cref="Conflicts"/>, and saves it, so each one is announced
    /// once. Conflicts that no longer exist are forgotten, so the same tie announces again if it ever comes back. Nothing is saved when
    /// there is nothing new, and nothing is written over a remap file that was ignored at load (an unknown version, a broken file, remaps
    /// that no longer resolve): the record then lasts for this session only, so the person's file is never lost to a notice.
    /// </summary>
    public async Task MarkConflictsNoticedAsync(CancellationToken ct = default)
    {
        if (NewConflicts.Count == 0)
        {
            return;
        }

        var document = Document with { NoticedConflicts = [.. Conflicts.Select(c => c.Key).Distinct(StringComparer.Ordinal)] };
        if (_fileLoaded)
        {
            await _store.SaveAsync(document, ct).ConfigureAwait(false);
        }

        Document = document;
    }

    // Which command keeps a shared mnemonic before the person chooses follows the order of the defaults (the shell's first, then the
    // modules in load order). Once a conflict has been announced, its holder is put first, so a later change in module order does not
    // hand the mnemonic to the other command or announce the same tie again.
    private static IReadOnlyList<MnemonicAssignment> HoldersFirst(IReadOnlyList<MnemonicAssignment> defaults, IReadOnlyList<string>? noticed)
    {
        var holders = (noticed ?? [])
            .Select(key => key.Split('|'))
            .Where(parts => parts.Length == 3)
            .Select(parts => (Mnemonic: parts[0], CommandId: parts[1]))
            .ToHashSet();
        if (holders.Count == 0)
        {
            return defaults;
        }

        // Each holder moves ahead of the other defaults on its own mnemonic only. Everything else keeps its place, so no command's
        // primary and no other tie changes with it.
        var result = defaults.ToList();
        foreach (var holder in defaults.Where(a => holders.Contains((a.Mnemonic, a.CommandId))))
        {
            var from = result.IndexOf(holder);
            var to = result.FindIndex(a => a.Mnemonic == holder.Mnemonic);
            if (to >= 0 && to < from)
            {
                result.RemoveAt(from);
                result.Insert(to, holder);
            }
        }

        return result;
    }

    private async Task<MnemonicRemapResult> CommitAsync(MnemonicRemapResult result, CancellationToken ct)
    {
        if (!result.Accepted)
        {
            return result;
        }

        await _store.SaveAsync(result.Document, ct).ConfigureAwait(false);
        if (!TryApply(result.Document))
        {
            return MnemonicRemapResult.Reject(Document, "The change was saved but does not resolve; the previous mnemonics stay in force.");
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private bool TryApply(MnemonicOverrideDocument document)
    {
        var assignments = new List<MnemonicAssignment>(_defaults);
        assignments.AddRange(MnemonicRemapper.PersonAssignments(_defaults, document, _titles));
        var resolution = MnemonicResolver.Resolve(assignments, _actorIsOwner);
        var session = MnemonicSession.TryCreate(resolution, _paletteKeys, _options);
        if (session is null)
        {
            return false;
        }

        _log.Record(resolution.Notices);
        _log.Record(resolution.Conflicts.Select(c => new MnemonicNotice(
            c.Key + "|conflict",
            $"Mnemonic '{c.Mnemonic}' is shared by '{c.Holder.CommandId}' and '{c.Challenger.CommandId}'; '{c.Holder.CommandId}' keeps it until the person chooses in the palette.")));
        Notices = resolution.Notices;
        Conflicts = resolution.Conflicts;
        Session = session;
        Rows = MnemonicListing.Build(resolution.Effective);
        Document = document;
        return true;
    }
}
