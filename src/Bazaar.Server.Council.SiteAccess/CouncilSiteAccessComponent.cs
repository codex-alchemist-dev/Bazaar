using Bazaar.Server.Council.Service;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Council.SiteAccess;

/// <summary>
/// The <c>site_allowlist</c> Council motion (docs/design/10-council-and-voting.md; doc 59 section 7). Opens site votes and passes a
/// decided one to the site access policy. Without the account-approval module no decider is registered and a decided site vote
/// decides nothing. The triage store is a provider (<c>council-site-access-postgres</c>); with none registered the motion service
/// cannot be resolved, so no site vote can be opened.
/// </summary>
public sealed class CouncilSiteAccessComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-site-access",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["council"],
        Provides: ["feature:council-site-access"],
        SoftDependsOn: ["account-approval"],
        Description: "Lets the Council vote on opening a site for login-free reading and passes the result to the site access policy.",
        Tags: ["company", "approvals"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(Manifest);

        // No in-memory triage store is registered: the Postgres provider supplies ISiteTriageStore. Without it the decided-vote sink
        // still runs (its store is optional) and the motion service is simply not resolvable, so no site vote opens (degrade, do not fail).
        services.TryAddSingleton<SiteAllowlistMotionService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDecidedVoteSink, SiteAllowlistVoteSink>());
    }
}
