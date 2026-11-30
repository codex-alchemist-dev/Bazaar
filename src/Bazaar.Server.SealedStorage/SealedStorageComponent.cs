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
        services.AddModuleHealth(Manifest);
        var dataRoot = configuration[KekComponent.DataRootKey]
            ?? throw new InvalidOperationException($"{KekComponent.DataRootKey} is required to place sealed storage.");
        services.TryAddSingleton<ISealAnchor>(_ => new FileSealAnchor(Path.Combine(dataRoot, "sealed-anchor")));
        // The KEK module finds this through the container when it opens the key (migration of a plain key file); it needs no KEK or store.
        services.TryAddSingleton<IKekWrapVerifier>(sp => new SealedKekWrapVerifier(Path.Combine(dataRoot, "sealed"), sp.GetServices<ISealedScopeNameSource>()));
        services.AddSingleton<ISealedStore>(sp => new SealedStore(
            new SealedStoreOptions { RootPath = Path.Combine(dataRoot, "sealed") },
            sp.GetRequiredService<IKekProvider>(),
            sp.GetRequiredService<ISealAnchor>(),
            sp.GetRequiredService<ISealAuditSink>()));
    }
}
