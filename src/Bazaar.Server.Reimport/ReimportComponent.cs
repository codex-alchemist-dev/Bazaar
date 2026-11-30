using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reimport;

/// <summary>
/// Idempotent re-import with a three-way diff (docs/design/76-reimport-and-export-framework.md section 6). Its SQL is the <c>reimport</c>
/// migration namespace under <c>Data/Sql/reimport</c>. Ports with no production binding fail closed: no token verifier means every token
/// is rejected, no scanner means every source is refused, no delegation policy means nobody decides on behalf of another member, and the
/// snapshot and session stores fail at resolve time until a Postgres store is bound (the in-memory stores are for tests).
/// </summary>
public sealed class ReimportComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "reimport";

    /// <summary>The manifest. <c>portability</c> and <c>export-framework</c> are soft edges until those components exist (doc 76 section 6.1 lists them as hard).</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:reimport"],
        SoftDependsOn: ["portability", "export-framework", "gc", "vault", "ryusei", "kodo", "narrative"],
        EnabledByDefault: false,
        Description: "Idempotent re-import with a per-field three-way diff. Conflicts always go to a human and GC history is never rewritten.",
        Tags: ["portability", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ReimportHealth.ResolverSelfTest,
            ModuleProbe.Resolves<ISnapshotStore>(),
            ModuleProbe.Resolves<IReimportSessionStore>(),
            ModuleProbe.Resolves<ISnapshotTokenVerifier>());
        services.AddSingleton<ISettingContribution, ReimportSettingContribution>();
        AddBazaarReimport(services);
    }

    /// <summary>Registers the service and a fail-closed default for each port that has no production binding.</summary>
    public static IServiceCollection AddBazaarReimport(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IReimportSettings>(new DefaultReimportSettings());
        services.TryAddSingleton<ISnapshotStore>(_ => throw Unbound(nameof(ISnapshotStore)));
        services.TryAddSingleton<IReimportSessionStore>(_ => throw Unbound(nameof(IReimportSessionStore)));
        services.TryAddSingleton<ISnapshotTokenVerifier, FailClosedSnapshotTokenVerifier>();
        services.TryAddSingleton<IReimportContentScanner, FailClosedContentScanner>();
        services.TryAddSingleton<IOnBehalfOfAuthorizer, FailClosedOnBehalfOfAuthorizer>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IReimportService, ReimportService>();
        return services;
    }

    private static InvalidOperationException Unbound(string port) => new(
        $"Reimport port {port} has no production binding yet (docs/design/76-reimport-and-export-framework.md section 6.3). " +
        "Re-import cannot run until a Postgres store over the reimport migration namespace is bound.");
}

/// <summary>Registration extensions for the module.</summary>
public static class ReimportServiceCollectionExtensions
{
    /// <inheritdoc cref="ReimportComponent.AddBazaarReimport(IServiceCollection)" />
    public static IServiceCollection AddBazaarReimport(this IServiceCollection services) => ReimportComponent.AddBazaarReimport(services);
}
