using Bazaar.UpdateFeed;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Release.Sbom;

/// <summary>
/// The SBOM and signed-release module (doc 49 section 3, SBOM and signed releases DECIDED; SLSA level 3 and reproducible builds PLANNED, not a
/// gate). It generates a CycloneDX 1.6 SBOM from the locked package graph, signs it with the archives through the update-feed signer,
/// verifies it on the client side, and gates promotion past canary on a known critical vulnerability. Optional and off by default. It
/// holds and creates no key: with no signer a publish is refused.
/// </summary>
public sealed class ReleaseSbomComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "release-sbom",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["update-feed", "identity-signing", "rollout"],
        Provides: ["feature:release-sbom"],
        EnabledByDefault: false,
        Description: "CycloneDX 1.6 SBOM per release, signed with its archives, verified by clients, with a vulnerability and licence gate on promotion.",
        Tags: ["security", "updates", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = SbomOptions.Read(configuration);
        services.AddSingleton<IModuleHealth>(sp => new SbomHealth(ManifestDefinition, sp.GetService<IUpdateFeedSigner>() is not null, options));
        services.TryAddSingleton(options);
        services.TryAddSingleton<ISbomValidator, SbomValidator>();
        services.TryAddSingleton<IPackageGraphSource>(_ => new AssetsPackageGraphSource(options.AssetsRoots));
        services.TryAddSingleton<ISbomGenerator>(sp => new CycloneDxGenerator(sp.GetRequiredService<IPackageGraphSource>(), sp.GetRequiredService<ISbomValidator>()));
        services.TryAddSingleton<IAdvisorySource>(_ => options.AdvisoryFile is { } file ? new FileAdvisorySource(file) : new UnconfiguredAdvisorySource());
        services.TryAddSingleton<ISbomScanner>(sp => new SbomScanner(sp.GetRequiredService<IAdvisorySource>(), options));
        var feed = configuration["Bazaar:UpdateFeed:Path"] is { Length: > 0 } p ? p
            : configuration["Bazaar:Host:DataRoot"] is { Length: > 0 } root ? Path.Combine(root, "update-feed") : null;
        if (feed is not null)
        {
            services.TryAddSingleton<ISignedSbomStore>(_ => new FileSignedSbomStore(feed));
            services.TryAddSingleton<IReleasePromotionGate>(sp => new ReleasePromotionGate(
                sp.GetRequiredService<ISignedSbomStore>(), sp.GetRequiredService<ISbomValidator>(), sp.GetRequiredService<ISbomScanner>(), options));
        }

        // Without a signer there is no attester: the feed then refuses to publish while this module is on (it never publishes unsigned).
        services.TryAddSingleton<IReleaseSbomAttester>(sp => sp.GetService<IUpdateFeedSigner>() is { } signer
            ? new ReleaseSbomAttester(sp.GetRequiredService<ISbomGenerator>(), signer, options)
            : new RefusingAttester());
    }
}

internal sealed class RefusingAttester : IReleaseSbomAttester
{
    public ValueTask<SignedSbom> AttestAsync(string version, IReadOnlyList<SbomArchive> archives, CancellationToken cancellationToken = default) =>
        throw new SbomException("no update-feed signer is registered, so the SBOM cannot be signed");
}

internal sealed class SbomHealth(ComponentManifest manifest, bool hasSigner, SbomOptions options) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(
        !hasSigner ? new HealthResult(HealthStatus.Warn, "no signer registered; publishing is refused", new Dictionary<string, string>())
        : options.AssetsRoots.Count == 0 ? new HealthResult(HealthStatus.Warn, "no restore folders configured; no SBOM can be produced", new Dictionary<string, string>())
        : options.AdvisoryFile is null ? new HealthResult(HealthStatus.Warn, "no advisory source configured; the promotion gate holds builds", new Dictionary<string, string>())
        : new HealthResult(HealthStatus.Pass, "signer, package graph and advisory source configured", new Dictionary<string, string>()));

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no self-test yet"));
}
