using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vault.Git;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vault.Git;

/// <summary>
/// The LibGit2 provider of the Vault's git seam (doc 18, decision C12). It registers the engine behind
/// <see cref="IGitProvider"/> and <see cref="IVaultTimeTravel"/>. The Vault component (<c>Bazaar.Server.Vault</c>) is
/// engine-neutral and resolves these contracts; the host composes this provider next to it.
/// </summary>
public sealed class VaultGitComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vault.git.libgit2",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["vault"],
        SoftDependsOn: ["git"],
        Provides: ["provider:vault-git"],
        Description: "LibGit2 provider of the Vault's git engine, supplying the git and time-travel services the Vault uses.",
        Tags: ["vault", "git", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        // The engine is wrapped so engine failures surface as the neutral GitOperationException.
        services.TryAddSingleton<LibGit2GitProvider>(sp => new LibGit2GitProvider(
            sp.GetService<IGitRepositoryDirectory>(),
            sp.GetService<IGitRemoteTransport>()));
        services.TryAddSingleton<IGitProvider>(sp => new GitOperationErrorMapping(sp.GetRequiredService<LibGit2GitProvider>()));
        services.TryAddSingleton<IGitBranchWriter>(sp => new GitOperationErrorMapping(sp.GetRequiredService<LibGit2GitProvider>()));
        services.TryAddSingleton<IVaultTimeTravel, LibGit2VaultTimeTravel>();
    }
}
