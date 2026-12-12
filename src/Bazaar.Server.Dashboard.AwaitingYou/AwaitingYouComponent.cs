using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Dashboard.AwaitingYou;

/// <summary>Adds the "Awaiting you" section to the start-screen dashboard (docs/design/02 and 28). Without a reader provider the section is left out.</summary>
public sealed class AwaitingYouComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dashboard-awaiting-you",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["dashboard"],
        Provides: ["dashboard:section:awaiting-you"],
        Description: "Adds the awaiting-you section (approvals, account requests, cards in Review, Psych Ward) to the start-screen dashboard.",
        Tags: ["dashboard"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IDashboardSectionSource, AwaitingYouSource>();
    }
}
