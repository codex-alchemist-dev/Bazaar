using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedStorage;

/// <summary>
/// The sealed storage module (doc 61). It registers <see cref="ISealedStore"/> over the active <see cref="IKekProvider"/>.
/// Folders come from <c>Bazaar:Host:DataRoot</c>: scopes in <c>sealed</c>, the local anchor in <c>sealed-anchor</c>. A host that
/// registers its own <see cref="ISealAnchor"/> (for example the audit-log anchor) wins. <see cref="ISealAuditSink"/> must be registered by the
/// host: there is no silent default, because a store that cannot audit tamper must not start.
/// </summary>
public sealed class SealedStorageComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-storage",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["security:sealed-storage"],
        Description: "Encrypts and tamper-checks on-disk data through the active key provider, with scopes kept in the host data folder.",
        Tags: ["security", "storage", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<SealTamperLatch>();
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("no-seal-tamper", sp => sp.GetRequiredService<SealTamperLatch>().Tampered ? ProbeOutcome.Broken : ProbeOutcome.Ok));
        var dataRoot = configuration[KekComponent.DataRootKey]
            ?? throw new InvalidOperationException($"{KekComponent.DataRootKey} is required to place sealed storage.");
        services.TryAddSingleton<ISealAnchor>(_ => new FileSealAnchor(Path.Combine(dataRoot, "sealed-anchor")));
        // The KEK module finds this through the container when it opens the key (migration of a plain key file); it needs no KEK or store.
        services.AddSingleton<ISealedScopeNameSource, SealedIndexScopeNameSource>();
        services.TryAddSingleton<IKekWrapVerifier>(sp => new SealedKekWrapVerifier(Path.Combine(dataRoot, "sealed"), sp.GetServices<ISealedScopeNameSource>()));
        services.AddSingleton(sp => new SealedStore(
            new SealedStoreOptions { RootPath = Path.Combine(dataRoot, "sealed") },
            sp.GetRequiredService<IKekProvider>(),
            sp.GetRequiredService<ISealAnchor>(),
            sp.GetRequiredService<ISealAuditSink>()));
        services.AddSingleton<ISealedStore>(sp => sp.GetRequiredService<SealedStore>());
        // Found only by the KEK generation jobs (never as IKekKeyedRewrapStore, which the secret store's rotation resolves singly). The store is resolved when a job
        // runs, so a host that cannot open it makes the job report the store as unavailable instead of failing the start.
        services.AddSingleton<IKekGenerationKeyedRewrapStore>(sp => new SealedLiveRewrapStore(sp.GetRequiredService<SealedStore>));
        services.AddSingleton<ISealedScopeIndex>(sp => sp.GetRequiredService<SealedStore>());
    }
}

/// <summary>Names the reserved scope-index scope, so the KEK wrap check tests its header like any other scope's.</summary>
internal sealed class SealedIndexScopeNameSource : ISealedScopeNameSource
{
    public ValueTask<IReadOnlyCollection<string>> ListScopeNamesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyCollection<string>>([SealedStore.IndexScopeName]);
}
