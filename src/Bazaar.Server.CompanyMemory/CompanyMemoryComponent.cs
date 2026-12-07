using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vault.Access;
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
/// <c>Bazaar:CompanyMemory:VaultRepoPath</c> setting names the Vault checkout, decisions go to the Vault. Otherwise
/// the stores refuse writes and read nothing; no decision or page is ever held in process memory.
/// </remarks>
public sealed class CompanyMemoryComponent : ICdaxModule
{
    /// <summary>Configuration section for this module.</summary>
    public const string SectionName = "Bazaar:CompanyMemory";

    /// <summary>Configuration section that binds <see cref="CompanyKnowledgeOptions"/> (the company knowledge tier, doc 08 section 6).</summary>
    public const string KnowledgeSectionName = "Bazaar:CompanyKnowledge";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company-memory",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:company-memory", "feature:company-knowledge"],
        SoftDependsOn: ["vault", "constellation", "git", "identity"],
        Description: "Company memory and company knowledge tier. Records decision chains and stages, checks and admits company notes in the Vault.",
        Tags: ["company", "memory", "vault"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, CompanyMemoryEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var repoPath = configuration.GetSection(SectionName)["VaultRepoPath"];

        services.TryAddSingleton<ICompanyDecisionStore>(sp =>
            !string.IsNullOrWhiteSpace(repoPath)
            && sp.GetService<IGitProvider>() is { } git
            && sp.GetService<IVaultWriter>() is { } writer
                ? new VaultCompanyDecisionStore(git, writer, repoPath)
                : new UnconfiguredCompanyDecisionStore());
        services.TryAddSingleton<IKnowledgePageStore>(sp =>
            !string.IsNullOrWhiteSpace(repoPath)
            && sp.GetService<IGitProvider>() is { } git
            && sp.GetService<IVaultPageWriter>() is { } pageWriter
                ? new VaultKnowledgePageStore(git, pageWriter, repoPath)
                : new UnconfiguredKnowledgePageStore());

        // The index is derived from the Vault and rebuildable, so without a database provider it holds nothing. The Postgres index
        // replaces this from Bazaar.Server.CompanyMemory.Postgres (AddBazaarCompanyMemoryPostgres) when a data source exists.
        services.TryAddSingleton<IDecisionLinkIndex, UnconfiguredDecisionLinkIndex>();
        services.TryAddSingleton<ICompanyMemory>(sp => new CompanyMemoryService(
            sp.GetRequiredService<ICompanyDecisionStore>(),
            sp.GetRequiredService<IDecisionLinkIndex>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<CompanyMemoryService>>(),
            sp.GetRequiredService<IKnowledgePageStore>()));

        services.TryAddSingleton(ReadOptions(configuration.GetSection(KnowledgeSectionName)));
        services.TryAddSingleton<CompanyCandidateRegistry>();

        // The same registry answers the access rule, so VaultPathAccess (built by the host) can resolve it.
        services.TryAddSingleton<ICompanyCandidateProposers>(sp => sp.GetRequiredService<CompanyCandidateRegistry>());
        services.TryAddSingleton<ICompanySanitizerTerms, EmptyCompanySanitizerTerms>();

        // Quarantine state comes from the runtime when it registers an IAgentStateReader. With none, agent proposals are refused (fail closed).
        services.TryAddSingleton<ICompanyAgentQuarantine>(sp =>
            sp.GetService<Bazaar.Server.Identity.IAgentStateReader>() is { } state
                ? new AgentStateCompanyQuarantine(state)
                : new AllQuarantinedCompanyQuarantine());
        services.TryAddSingleton<ICompanyKnowledgeAudit, NullCompanyKnowledgeAudit>();
        services.TryAddSingleton(sp => new CompanyKnowledgeService(
            sp.GetService<IMemoryVault>() ?? throw new InvalidOperationException(
                "CompanyKnowledgeService needs IMemoryVault, which the memory component registers when Memory:Vault:RepoPath is set."),
            sp.GetService<IVaultAccess>() ?? new VaultPathAccess(
                new StaticProjectMembership(new Dictionary<string, ProjectMembers>())),
            sp.GetRequiredService<CompanyCandidateRegistry>(),
            sp.GetRequiredService<CompanyKnowledgeOptions>(),
            sp.GetRequiredService<ICompanySanitizerTerms>(),
            sp.GetService<ICompanyAgentQuarantine>(),
            sp.GetRequiredService<ICompanyKnowledgeAudit>(),
            sp.GetService<TimeProvider>()));
    }

    /// <summary>
    /// Reads the operator options. Absent keys keep the defaults. A value that does not parse, or that would loosen what doc 08 fixes
    /// (a negative window, an <c>Admission</c> below the review window, fewer than one confirming project), fails at start.
    /// </summary>
    internal static CompanyKnowledgeOptions ReadOptions(IConfigurationSection section)
    {
        var options = new CompanyKnowledgeOptions();
        options = options with
        {
            ReviewDays = Int(section, "ReviewDays", options.ReviewDays, 0, 365),
            ConfirmedMinProjects = Int(section, "ConfirmedMinProjects", options.ConfirmedMinProjects, 1, 100),
            ReviewIntervalDaysT2 = Int(section, "ReviewIntervalDaysT2", options.ReviewIntervalDaysT2, 1, 3650),
            ReviewIntervalDaysT3 = Int(section, "ReviewIntervalDaysT3", options.ReviewIntervalDaysT3, 1, 3650),
            MaxProposalsPerAgentWeek = Int(section, "MaxProposalsPerAgentWeek", options.MaxProposalsPerAgentWeek, 0, 1000),
        };

        if (section["Admission"] is { Length: > 0 } admission)
        {
            options = options with
            {
                MinAuthority = admission switch
                {
                    "review-window" => CompanyAdmissionAuthority.ReviewWindow,
                    "council" => CompanyAdmissionAuthority.Council,
                    "owner" => CompanyAdmissionAuthority.Owner,
                    _ => throw new InvalidOperationException($"{KnowledgeSectionName}:Admission '{admission}' is not review-window, council or owner."),
                },
            };
        }

        return section["WriterAgentId"] is { Length: > 0 } writer ? options with { WriterAgentId = writer } : options;
    }

    private static int Int(IConfigurationSection section, string key, int fallback, int min, int max)
    {
        if (section[key] is not { Length: > 0 } text)
        {
            return fallback;
        }

        if (!int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            throw new InvalidOperationException($"{KnowledgeSectionName}:{key} must be a whole number from {min} to {max}.");
        }

        return value;
    }
}

/// <summary><see cref="ICompanyAgentQuarantine"/> over the runtime's <see cref="Bazaar.Server.Identity.IAgentStateReader"/>.</summary>
public sealed class AgentStateCompanyQuarantine(Bazaar.Server.Identity.IAgentStateReader state) : ICompanyAgentQuarantine
{
    /// <inheritdoc />
    public bool IsQuarantined(string agentId) => state.IsQuarantined(agentId);
}

/// <summary>The fail-closed default when the host has no agent state: every agent counts as quarantined, so no agent proposes and none reads <c>company/</c> through this source.</summary>
public sealed class AllQuarantinedCompanyQuarantine : ICompanyAgentQuarantine
{
    /// <inheritdoc />
    public bool IsQuarantined(string agentId) => true;
}
