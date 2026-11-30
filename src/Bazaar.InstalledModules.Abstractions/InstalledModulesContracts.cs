namespace Bazaar.InstalledModules;

/// <summary>
/// The owner's explicit enable choices for the modules this build ships (docs/design/BAZAAR-COMPONENTS.md section 3, "Owner-managed
/// install set and uninstall", PROPOSED). A module with no entry follows its manifest's <c>enabledByDefault</c>. "Uninstalled" is an entry
/// of <c>false</c>: the module is not registered and its data stays.
/// </summary>
public sealed record InstalledModulesState(long Revision, IReadOnlyDictionary<string, bool> Choices)
{
    /// <summary>No choices yet: every module follows its manifest default.</summary>
    public static InstalledModulesState Empty { get; } = new(0, new Dictionary<string, bool>());
}

/// <summary>Where the choices live. The shipped store is a file beside the data directory, readable before the service graph is built.</summary>
public interface IInstalledModulesStore
{
    /// <summary>Reads the current state. A missing file is <see cref="InstalledModulesState.Empty"/>.</summary>
    InstalledModulesState Read();

    /// <summary>Writes <paramref name="next"/> as revision <c>expectedRevision + 1</c>. Returns null when the stored revision is not <paramref name="expectedRevision"/>.</summary>
    InstalledModulesState? TryWrite(IReadOnlyDictionary<string, bool> choices, long expectedRevision);
}

/// <summary>What a change would do. <see cref="Blockers"/> make it refused; <see cref="Degraded"/> modules keep running with less.</summary>
public sealed record InstalledChangePreview(string ModuleId, bool Enable, bool Allowed, IReadOnlyList<string> Blockers, IReadOnlyList<string> Degraded, string? Reason);

/// <summary>The result of a committed change.</summary>
public sealed record InstalledChangeResult(bool Committed, long Revision, InstalledChangePreview Preview, bool RestartRequired);

/// <summary>Owner-managed install and uninstall of the modules a build ships. Changes take effect at the next start.</summary>
public interface IInstalledModules
{
    /// <summary>Every shipped module with its effective state.</summary>
    IReadOnlyList<InstalledModuleInfo> List();

    /// <summary>Dry run. Writes nothing.</summary>
    InstalledChangePreview Preview(string moduleId, bool enable);

    /// <summary>
    /// Writes the install set for a whole selection: every shipped module in <paramref name="selectedModuleIds"/> is on, every other is off.
    /// Ids the build does not ship are ignored. A selection that leaves an enabled module without a hard dependency is refused and writes nothing.
    /// </summary>
    Task<InstalledChangeResult> ApplySelectionAsync(string actor, IReadOnlyCollection<string> selectedModuleIds, CancellationToken ct = default);

    /// <summary>
    /// The text of <c>installed-modules.json</c> for a selection, without writing it, so a build can carry the install set into a new runtime slot.
    /// Returns null with the problems when the selection is invalid (same rules as <see cref="ApplySelectionAsync"/>).
    /// </summary>
    string? RenderSelection(IReadOnlyCollection<string> selectedModuleIds, out IReadOnlyList<string> problems);

    /// <summary>Commits against <paramref name="expectedRevision"/>. A refused or stale change commits nothing. <paramref name="actor"/> is the canonical <c>kind:id</c> principal.</summary>
    Task<InstalledChangeResult> SetEnabledAsync(string actor, string moduleId, bool enable, long expectedRevision, CancellationToken ct = default);
}

/// <summary>One shipped module and whether it is on.</summary>
public sealed record InstalledModuleInfo(string Id, bool Enabled, bool EnabledByDefault, bool Explicit, bool Kernel);

/// <summary>Where a committed change is audited. The component adapts the install gate's audit store to this seam, so the library does not reference it.</summary>
public interface IInstalledModulesAudit
{
    /// <summary>Records one change. <paramref name="kind"/> is <c>module.enabled</c> or <c>module.disabled</c>.</summary>
    Task RecordAsync(DateTimeOffset at, string actor, string kind, string moduleId, long revision, CancellationToken ct = default);
}
