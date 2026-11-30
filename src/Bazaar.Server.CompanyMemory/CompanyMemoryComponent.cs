using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CompanyMemory;

/// <summary>
/// Company Memory (docs/design/25-company-systems-knowledge.md, docs/design/08-memory-system.md section 6) as a Bazaar
/// Component. Institutional memory and decision chains live as Markdown in the Vault; this module records decisions through
/// the Vault writer and rebuilds the chain from the files. Host composition is the only caller of <see cref="AddServices"/>.
/// </summary>
/// <remarks>
/// Vault is a soft dependency. When the host registers an <see cref="IGitProvider"/> and a <see cref="IVaultWriter"/> and the
/// <c>Bazaar:CompanyMemory:VaultRepoPath</c> setting names the Vault checkout, decisions go to the Vault. Otherwise the
/// in-memory store keeps them for the life of the process.
/// </remarks>
public sealed class CompanyMemoryComponent : ICdaxModule
{
    /// <summary>Configuration section for this module.</summary>
    public const string SectionName = "Bazaar:CompanyMemory";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company-memory",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:company-memory"],
        SoftDependsOn: ["vault", "git"],
        Description: "Company memory. Records decisions and their chains as Markdown notes in the Vault.",
        Tags: ["company", "memory", "vault"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var repoPath = configuration.GetSection(SectionName)["VaultRepoPath"];

        services.TryAddSingleton<ICompanyDecisionStore>(sp =>
            !string.IsNullOrWhiteSpace(repoPath)
            && sp.GetService<IGitProvider>() is { } git
            && sp.GetService<IVaultWriter>() is { } writer
                ? new VaultCompanyDecisionStore(git, writer, repoPath)
                : new InMemoryCompanyDecisionStore());
        services.TryAddSingleton<IKnowledgePageStore>(sp =>
            !string.IsNullOrWhiteSpace(repoPath)
            && sp.GetService<IGitProvider>() is { } git
            && sp.GetService<IVaultPageWriter>() is { } pageWriter
                ? new VaultKnowledgePageStore(git, pageWriter, repoPath)
                : new InMemoryKnowledgePageStore());

        // In-memory index is a singleton, so a host without a database keeps its edges between calls. The Postgres index
        // replaces it from Bazaar.Server.CompanyMemory.Postgres (AddBazaarCompanyMemoryPostgres) when a data source exists.
        services.TryAddSingleton<IDecisionLinkIndex>(_ => new InMemoryDecisionLinkIndex());
        services.TryAddSingleton<ICompanyMemory>(sp => new CompanyMemoryService(
            sp.GetRequiredService<ICompanyDecisionStore>(),
            sp.GetRequiredService<IDecisionLinkIndex>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<CompanyMemoryService>>(),
            sp.GetRequiredService<IKnowledgePageStore>()));
    }
}
