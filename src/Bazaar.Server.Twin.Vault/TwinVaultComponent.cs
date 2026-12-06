using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Twin;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Twin.Vault;

/// <summary>
/// The Vault adapter of the Digital Twin (doc 25, "Digital Twin"): follows the Vault writer and signals the Twin when a commit
/// changes a project's Vault area. Both ends are soft. Without the Vault repository (<c>Memory:Vault:RepoPath</c>) nothing is
/// registered, and without the Twin or a git provider the observer does nothing.
/// </summary>
public sealed class TwinVaultComponent : ICdaxModule
{
    /// <summary>The Vault repository the writer commits to; the same key the Vault module reads.</summary>
    public const string RepoPathKey = "Memory:Vault:RepoPath";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "twin-vault",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["twin:source:vault"],
        SoftDependsOn: ["twin", "vault", "git"],
        Description: "Signals the Digital Twin when a Vault commit changes a project's pages, so its facts are rebuilt.",
        Tags: ["company", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var repoPath = configuration[RepoPathKey];
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            return;
        }

        services.AddDegradationNeed(ManifestDefinition.Id, "observer", typeof(IGitProvider), typeof(ITwinChangeSignal));
        services.AddSingleton<IVaultCommitObserver>(sp => new VaultTwinChangeObserver(
            sp.GetService<IGitProvider>() is { } git ? (from, to, ct) => git.DiffAsync(repoPath, from, to, ct) : null,
            () => sp.GetService<ITwinChangeSignal>()));
    }
}
