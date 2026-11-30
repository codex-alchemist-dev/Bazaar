using System.Text.Json.Nodes;
using Bazaar.Install.Abstractions;
using Bazaar.InstalledModules;

namespace Bazaar.Install;

/// <summary>Adapts the install gate's audit store to the install-set module's audit seam (BAZAAR-COMPONENTS section 3).</summary>
public sealed class InstallStoreAudit(IModuleInstallStore store) : IInstalledModulesAudit
{
    /// <inheritdoc />
    public Task RecordAsync(DateTimeOffset at, string actor, string kind, string moduleId, long revision, CancellationToken ct = default) =>
        store.RecordInstalledAsync(new InstallAuditEntry(at, actor, kind, new JsonObject { ["module"] = moduleId, ["revision"] = revision, ["dataKept"] = true }), ct);
}

internal sealed class NoAudit : IInstalledModulesAudit
{
    public static NoAudit Instance { get; } = new();

    public Task RecordAsync(DateTimeOffset at, string actor, string kind, string moduleId, long revision, CancellationToken ct = default) => Task.CompletedTask;
}
