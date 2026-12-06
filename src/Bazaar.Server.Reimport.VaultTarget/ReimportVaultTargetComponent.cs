using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reimport.VaultTarget;

/// <summary>
/// The Vault re-import target as a provider module (doc 76 sections 6.1 and 6.5): it adds <see cref="VaultFileTarget"/> to the set of
/// <see cref="IReimportTarget"/>s the Reimport service writes through. Until the Vault writer, a git adapter and a merge policy are bound it
/// writes nothing: every path needs approval and none is approved, and a missing writer reports the target as not writable.
/// </summary>
public sealed class ReimportVaultTargetComponent : ICdaxModule
{
    /// <summary>The manifest. Optional and off by default.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-vault-target",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["reimport", "vault"],
        Provides: ["reimport-target:vault_file"],
        EnabledByDefault: false,
        Description: "Re-imports Vault Markdown files as git merges on an import branch through the Vault writer.",
        Tags: ["reimport", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IVaultWriter>(),
            ModuleProbe.Resolves<IVaultImportBranches>(),
            ModuleProbe.Of("merge-policy-bound", sp => sp.GetService<IVaultMergePolicy>() is FailClosedVaultMergePolicy ? ProbeOutcome.NotWired : ProbeOutcome.Ok));
        services.TryAddSingleton<IVaultMergePolicy, FailClosedVaultMergePolicy>();
        services.TryAddSingleton(sp => new VaultImportMerger(
            sp.GetService<IVaultWriter>(), sp.GetService<IVaultImportBranches>(), sp.GetRequiredService<IVaultMergePolicy>()));
        services.AddSingleton<IReimportTarget>(sp => new VaultFileTarget(sp.GetRequiredService<VaultImportMerger>(), sp.GetService<IVaultImportBranches>()));
    }
}
