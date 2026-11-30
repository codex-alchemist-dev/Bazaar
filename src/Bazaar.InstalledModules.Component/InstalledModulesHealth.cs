using Cdax.Core;
using Cdax.Kodo.Modules;

namespace Bazaar.InstalledModules;

/// <summary>
/// The module's health contract (doc 46 section 10). Readiness is real: the owner's install-set file must be readable, because an
/// unreadable file would silently leave every module at its manifest default.
/// </summary>
public sealed class InstalledModulesHealth(ComponentManifest manifest, IInstalledModulesStore store) : IModuleHealth
{
    /// <inheritdoc />
    public string ModuleId => manifest.Id;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft))];

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    /// <inheritdoc />
    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        try
        {
            var state = store.Read();
            return ValueTask.FromResult(new HealthResult(HealthStatus.Pass, "install-set file readable", new Dictionary<string, string> { ["revision"] = state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(new HealthResult(HealthStatus.Fail, "install-set file unreadable: " + ex.GetType().Name, new Dictionary<string, string>()));
        }
    }

    /// <inheritdoc />
    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no self-test yet"));
}
