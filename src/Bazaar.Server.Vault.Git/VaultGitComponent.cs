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
        Provides: ["provider:vault-git"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<IGitProvider, LibGit2GitProvider>();
        services.TryAddSingleton<IVaultTimeTravel, LibGit2VaultTimeTravel>();
    }
}
