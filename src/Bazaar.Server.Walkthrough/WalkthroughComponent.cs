using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Walkthrough;

/// <summary>
/// The first-run walkthrough's server side as a Bazaar Component (doc 45 section 2.9, PROPOSED). It registers a refusing
/// preference store (the Postgres provider <c>AddBazaarWalkthroughPostgres</c> replaces it) and marks the component enabled, so
/// <see cref="WalkthroughRouting.MapBazaarWalkthrough"/> maps the routes. The caller resolver and the facts provider come from the modules
/// that own that knowledge (sign-in tokens, agents and Kanban); until they are registered the routes answer 503, never a guess.
/// </summary>
public sealed class WalkthroughComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "walkthrough",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:walkthrough"],
        SoftDependsOn: ["degradation"],
        Description: "First-run walkthrough on the server: keeps walkthrough preferences and reports setup facts to the client.",
        Tags: ["setup", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, WalkthroughModuleEndpoints>();
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<WalkthroughComponentMarker>();
        // No database, no preference store: the stand-in refuses and health names the missing database until the Postgres provider
        // replaces it (owner, 2026-12-06). The in-memory store stays as a test fake only.
        services.TryAddSingleton<IWalkthroughPrefsStore>(sp => new UnavailableWalkthroughPrefsStore(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "prefs-store", "Walkthrough Postgres")));
    }
}

/// <summary>Maps the walkthrough routes for a host that ships <see cref="WalkthroughComponent"/>.</summary>
public static class WalkthroughRouting
{
    /// <summary>Maps the routes when the component is enabled and nothing otherwise, so a host without it answers 404.</summary>
    public static IEndpointRouteBuilder MapBazaarWalkthrough(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        if (routes.ServiceProvider.GetService<WalkthroughComponentMarker>() is not null) routes.MapWalkthroughEndpoints();
        return routes;
    }
}

internal sealed class WalkthroughComponentMarker;
