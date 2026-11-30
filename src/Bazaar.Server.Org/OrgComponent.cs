using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Org;

/// <summary>
/// The Company Org Chart module (docs/design/24 section 2). Registers the loan and reports_to services and the agent directory. The relation
/// store is a provider: the host calls <c>AddBazaarOrgPostgres</c> (Bazaar.Server.Org.Postgres) to supply
/// <see cref="IOrgRelationStore"/> and <see cref="IOrgRelationReader"/>. Host composition maps <c>POST /company/org</c> with
/// <see cref="OrgReadRoute.MapCompanyOrg"/> and the owner write routes with <see cref="OrgWriteRoutes.MapCompanyOrgWrites"/>.
/// </summary>
public sealed class OrgComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "org",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc"],
        Provides: ["feature:company-org"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<OrgLoanService>();
        services.TryAddSingleton<OrgReportsToService>();
        services.TryAddSingleton<IOrgDirectory>(sp =>
            new AgentOrgDirectory(sp.GetRequiredService<IAgentDirectoryReader>(), sp.GetService<IBoardDirectoryReader>()));
    }
}
