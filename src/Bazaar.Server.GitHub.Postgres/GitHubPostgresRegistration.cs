using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.GitHub.Issues;
using Bazaar.Server.GitHub.Postgres.Adapter;
using Bazaar.Server.GitHub.Postgres.Ingress;
using Bazaar.Server.GitHub.Postgres.Issues;
using Bazaar.Server.GitHub.Postgres.Pr;
using Bazaar.Server.GitHub.Postgres.Processing;
using Bazaar.Server.GitHub.Postgres.Tools;
using Bazaar.Server.GitHub.Postgres.Webhooks;
using Bazaar.Server.GitHub.Postgres.Wire;
using Bazaar.Server.GitHub.Pr;
using Bazaar.Server.GitHub.Processing;
using Bazaar.Server.GitHub.Tools;
using Bazaar.Server.GitHub.Wire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
// The Ingress and Webhooks namespaces each hold a Pg store and an IGitHubDeliveryStore of the same name.
using IngressDeliveryStore = Bazaar.Server.GitHub.Ingress.IGitHubDeliveryStore;
using PgIngressDeliveryStore = Bazaar.Server.GitHub.Postgres.Ingress.PgGitHubDeliveryStore;
using PgWebhookDeliveryStore = Bazaar.Server.GitHub.Postgres.Webhooks.PgGitHubDeliveryStore;
using WebhookDeliveryStore = Bazaar.Server.GitHub.Webhooks.IGitHubDeliveryStore;

namespace Bazaar.Server.GitHub.Postgres;

/// <summary>
/// Registers the Postgres stores of the GitHub feature (doc 21, <c>github_*</c> tables) over the host's shared <c>NpgsqlDataSource</c>. A host
/// that has a database calls <see cref="AddBazaarGitHubPostgres"/>; without it the feature keeps its in-memory and no-op defaults.
/// The defaults the feature registers are replaced (<c>Replace</c>), so the call works before or after <c>AddBazaarGitHub</c>. The
/// other stores have no feature default and are TryAdd, so a host or a test can substitute one first.
/// </summary>
public static class GitHubPostgresRegistration
{
    /// <summary>Registers every Postgres-backed store of the GitHub feature. The host must register an <c>NpgsqlDataSource</c> first.</summary>
    public static IServiceCollection AddBazaarGitHubPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Replace(ServiceDescriptor.Singleton<IGitHubRateState>(sp => new PgGitHubRateState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IngressDeliveryStore>(sp => new PgIngressDeliveryStore(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGitHubMergedPrLookup>(sp => new PgGitHubMergedPrLookup(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGitHubPrLookup>(sp => new PgGitHubPrLookup(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGitHubAgentInstallations>(sp => new PgGitHubAgentInstallations(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGitHubPrReadModel>(sp => new PgGitHubPrReadModel(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<IForgeRegistry>(),
            sp.GetRequiredService<IGitHubGcDirectory>(),
            sp.GetRequiredService<GitHubIngressOptions>().InstallationId)));

        services.TryAddSingleton<WebhookDeliveryStore>(sp => new PgWebhookDeliveryStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGitHubDeliveryInbox>(sp => new PgGitHubDeliveryInbox(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGitHubGcDirectory>(sp => new PgGitHubGcDirectory(
            sp.GetRequiredService<NpgsqlDataSource>(), sp.GetRequiredService<GitHubIngressOptions>()));
        services.TryAddSingleton<IGitHubInboxWriter>(sp =>
            new InboxRepositoryGitHubInboxWriter(new InboxRepository(sp.GetRequiredService<NpgsqlDataSource>())));
        services.TryAddSingleton<IGitHubOwnerResolver>(sp => new PgGitHubOwnerResolver(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGitHubPrRowStore>(sp => new PgGitHubPrRowStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IGitHubIssueRowStore>(sp => new PgGitHubIssueRowStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
