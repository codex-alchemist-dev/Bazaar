using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Company.Http;

/// <summary>
/// The Company pane read routes (doc 24 section 5) as a Cdax module part: org directory, calendar, project health and interrupts behind
/// the HTTP surface guard. The routes are mapped by the host through <see cref="CompanyReadRoutes.MapBazaarCompanyReadRoutes"/>. Each route
/// is answered by its own module, and a missing module simply leaves its route unmapped or unanswered.
/// </summary>
public sealed class CompanyHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "company-http",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:company-http"],
        SoftDependsOn: ["http-auth", "org", "calendar", "health", "interrupts", "agent-turns", "settings"],
        Description: "HTTP read routes of the Company pane: org directory, calendar, project health and interrupts, behind the HTTP surface guard.",
        Tags: ["company", "http"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, CompanyHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
    }
}
