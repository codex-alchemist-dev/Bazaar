using System.Text.Json.Nodes;
using Bazaar.Install.Abstractions;
using Cdax.Core;

namespace Bazaar.InstalledModules;

/// <summary>
/// Install and uninstall as the docs define them (BAZAAR-COMPONENTS section 3): "uninstall" turns the module off and keeps its data. A change
/// is refused when it would leave an enabled module with a disabled hard dependency, or switch off a kernel module. Soft dependents are
/// listed as degraded, never refused. Each committed change is audited through <see cref="IModuleInstallStore"/> when one is present.
/// </summary>
public sealed class InstalledModulesService(
    IEnumerable<ComponentManifest> manifests,
    IInstalledModulesStore store,
    IModuleInstallStore? audit = null,
    TimeProvider? clock = null) : IInstalledModules
{
    private readonly Dictionary<string, ComponentManifest> _byId = manifests.ToDictionary(m => m.Id, StringComparer.Ordinal);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    public IReadOnlyList<InstalledModuleInfo> List()
    {
        var choices = store.Read().Choices;
        return _byId.Values
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .Select(m => new InstalledModuleInfo(
                m.Id,
                choices.TryGetValue(m.Id, out var on) ? on : m.EnabledByDefault,
                m.EnabledByDefault,
                choices.ContainsKey(m.Id),
                m.Kind == ComponentKind.Kernel))
            .ToList();
    }

    /// <inheritdoc />
    public InstalledChangePreview Preview(string moduleId, bool enable) => Preview(moduleId, enable, store.Read().Choices);

    /// <inheritdoc />
    public async Task<InstalledChangeResult> SetEnabledAsync(string actor, string moduleId, bool enable, long expectedRevision, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        var current = store.Read();
        var preview = Preview(moduleId, enable, current.Choices);
        if (!preview.Allowed || current.Revision != expectedRevision)
        {
            return new InstalledChangeResult(false, current.Revision, preview, false);
        }

        var next = new Dictionary<string, bool>(current.Choices, StringComparer.Ordinal);
        if (_byId[moduleId].EnabledByDefault == enable)
        {
            next.Remove(moduleId);
        }
        else
        {
            next[moduleId] = enable;
        }

        var written = store.TryWrite(next, expectedRevision);
        if (written is null)
        {
            return new InstalledChangeResult(false, store.Read().Revision, preview, false);
        }

        if (audit is not null)
        {
            await audit.RecordInstalledAsync(
                new InstallAuditEntry(
                    _clock.GetUtcNow(),
                    actor,
                    enable ? "module.enabled" : "module.disabled",
                    new JsonObject { ["module"] = moduleId, ["revision"] = written.Revision, ["dataKept"] = true }),
                ct).ConfigureAwait(false);
        }

        return new InstalledChangeResult(true, written.Revision, preview, RestartRequired: true);
    }

    private InstalledChangePreview Preview(string moduleId, bool enable, IReadOnlyDictionary<string, bool> choices)
    {
        if (!_byId.TryGetValue(moduleId, out var module))
        {
            return new InstalledChangePreview(moduleId, enable, false, [], [], "unknown-module");
        }

        bool On(ComponentManifest m) => choices.TryGetValue(m.Id, out var v) ? v : m.EnabledByDefault;

        if (enable)
        {
            var missing = module.DependsOn.Where(d => _byId.TryGetValue(d, out var dep) && !On(dep)).Order(StringComparer.Ordinal).ToList();
            return new InstalledChangePreview(moduleId, true, missing.Count == 0, missing, [], missing.Count == 0 ? null : "hard-dependency-off");
        }

        if (module.Kind == ComponentKind.Kernel)
        {
            return new InstalledChangePreview(moduleId, false, false, [], [], "kernel");
        }

        var blockers = _byId.Values.Where(m => On(m) && m.DependsOn.Contains(moduleId, StringComparer.Ordinal)).Select(m => m.Id).Order(StringComparer.Ordinal).ToList();
        var degraded = _byId.Values.Where(m => On(m) && m.Soft.Contains(moduleId, StringComparer.Ordinal)).Select(m => m.Id).Order(StringComparer.Ordinal).ToList();
        return new InstalledChangePreview(moduleId, false, blockers.Count == 0, blockers, degraded, blockers.Count == 0 ? null : "hard-dependents-on");
    }
}
