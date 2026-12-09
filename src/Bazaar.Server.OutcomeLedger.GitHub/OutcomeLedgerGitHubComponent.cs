using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OutcomeLedger.GitHub;

/// <summary>
/// Feeds the outcome ledger from forge PR facts (doc 21, "Merged-PR and revert facts for the outcome ledger", PROPOSED; doc 11). Composed only
/// with the outcome ledger. Without the GitHub module no PR is registered, so the resolver finds no agent and nothing is recorded.
/// </summary>
public sealed class OutcomeLedgerGitHubComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "outcome-ledger-github",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["outcome-ledger"],
        Provides: ["feature:outcome-ledger-github"],
        SoftDependsOn: ["github", "git", "degradation"],
        Description: "Records reverts of merged GitHub pull requests as outcomes for the PR author agent.",
        Tags: ["agents", "audit", "git"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarGitHubOutcomes(configuration);
    }
}

/// <summary>Composition of the GitHub outcome source.</summary>
public static class GitHubOutcomeCompositionExtensions
{
    /// <summary>
    /// Registers the ingest, the attribution resolver and the PR fact observer. The resolver reads the GitHub module's merged-PR lookup and
    /// agent directory when they are registered, otherwise it attributes nothing.
    /// </summary>
    public static IServiceCollection AddBazaarGitHubOutcomes(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(new GitHubOutcomeAttributionOptions
        {
            DefaultTag = configuration.GetSection(GitHubOutcomeAttributionOptions.ConfigurationSection)["DefaultTag"] is { Length: > 0 } tag ? tag : "unclassified",
        });
        services.TryAddSingleton<IPrAttributionResolver>(sp =>
            sp.GetService<IForgeMergedPrLookup>() is { } lookup && sp.GetService<IForgeAgentDirectory>() is { } agents
                ? new ForgePrAttributionResolver(lookup, agents, sp.GetRequiredService<GitHubOutcomeAttributionOptions>())
                : new NoPrAttributionResolver());
        services.TryAddSingleton(new GitHubOutcomeOptions());
        services.TryAddSingleton<GitHubOutcomeIngest>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IForgePrFactObserver, OutcomeLedgerForgePrFactObserver>());
        return services;
    }
}
