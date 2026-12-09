using Bazaar.Resilience;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Release.Sbom.Osv;

/// <summary>
/// The live advisory source for the SBOM promotion gate (doc 49 section 3.2, PROPOSED): OSV.dev with caching, bounded timeouts and a
/// fail-hold rule. Optional and off by default. When on it is the advisory source; the SBOM module's file source is used only when it is off.
/// </summary>
public sealed class ReleaseSbomOsvComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "release-sbom-osv",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["release-sbom"],
        Provides: ["feature:advisory-source-osv"],
        EnabledByDefault: false,
        Description: "Live OSV.dev vulnerability source for the release promotion gate, cached and bounded, holding on any failure.",
        Tags: ["security", "updates", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = OsvOptions.Read(configuration);
        services.AddSingleton(options);
        services.AddSingleton<IModuleHealth>(_ => new OsvHealth(ManifestDefinition));
        // Registered with Add, not TryAdd: the last registration wins, so this source takes over from the SBOM module's default whichever loads first.
        services.AddSingleton<IAdvisorySource>(sp => new OsvAdvisorySource(
            // The resilience layer adds the attempt timeout, a retry of safe failures, a circuit breaker and a concurrency cap (doc 05).
            ResilientHttpClient.Create(
                "release-sbom-osv",
                new HttpResilienceProfile { TotalTimeout = options.RequestTimeout, AttemptTimeout = options.RequestTimeout, MaxRetries = 1, MaxConcurrency = options.DetailConcurrency },
                new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }),
            options, sp.GetService<TimeProvider>() ?? TimeProvider.System));
    }
}

internal sealed class OsvHealth(ComponentManifest manifest) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) =>
        ValueTask.FromResult(new HealthResult(HealthStatus.Pass, "OSV advisory source configured; a failed lookup holds the gate", new Dictionary<string, string>()));

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no self-test yet"));
}
