using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Modules.Health;

/// <summary>
/// The health contract of a module that has no module-specific checks yet (doc 46 section 10). It is honest about that:
/// liveness passes because it does no I/O and runs only while the module's code runs; readiness passes and says its coverage is
/// <c>manifest</c>, because the host rolls a module's readiness up from its declared hard dependencies (doc 46 section 10.1); the
/// dependencies are the manifest's, hard and soft; and the self-test is <see cref="HealthStatus.Unknown"/>, never a pass, because
/// nothing was run (section 10.3 item 7). A module replaces it with its own contract when it has something real to check, and its
/// facts then no longer say <c>coverage=manifest</c>.
/// </summary>
public sealed class ManifestModuleHealth(ComponentManifest manifest) : IModuleHealth
{
    /// <summary>The fact key and value that mark a contract with no module-specific checks.</summary>
    public static readonly KeyValuePair<string, string> ManifestCoverage = new("coverage", "manifest");

    private static readonly IReadOnlyDictionary<string, string> _facts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ManifestCoverage.Key] = ManifestCoverage.Value,
    };

    private readonly ComponentManifest _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));

    /// <inheritdoc />
    public string ModuleId => _manifest.Id;

    /// <inheritdoc />
    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
    [
        .. manifest.DependsOn.Select(d => new DependencyDeclaration(d, DependencyKind.Hard)),
        .. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft)),
    ];

    /// <inheritdoc />
    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    /// <inheritdoc />
    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) =>
        ValueTask.FromResult(new HealthResult(HealthStatus.Pass, "no module-specific readiness check yet", _facts));

    /// <inheritdoc />
    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no module-specific self-test yet"));
}

/// <summary>Registers a module's health contract (doc 46 section 10, MANDATORY) from its own component.</summary>
public static class ModuleHealthServiceCollectionExtensions
{
    /// <summary>
    /// Registers the manifest-derived contract for <paramref name="manifest"/>. A component calls it first in its <c>AddServices</c>, so
    /// the contract exists even while the component is switched off, and replaces it by registering its own <see cref="IModuleHealth"/>
    /// under the same module id when it has real checks.
    /// </summary>
    public static IServiceCollection AddModuleHealth(this IServiceCollection services, ComponentManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(manifest);
        return services.AddSingleton<IModuleHealth>(new ManifestModuleHealth(manifest));
    }

    /// <summary>
    /// Registers a module-specific contract for <paramref name="manifest"/>: readiness runs <paramref name="probes"/> against the built
    /// provider and the facts say <c>coverage=probes</c>. The dependencies stay the manifest's.
    /// </summary>
    public static IServiceCollection AddModuleHealth(this IServiceCollection services, ComponentManifest manifest, params ModuleProbe[] probes)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(probes);
        if (probes.Length == 0)
        {
            return services.AddModuleHealth(manifest);
        }

        return services.AddSingleton<IModuleHealth>(sp => new ProbedModuleHealth(manifest, sp, probes));
    }
}
