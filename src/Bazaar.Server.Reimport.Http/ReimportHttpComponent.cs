using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.Http;

/// <summary>
/// The client-facing adapter of the re-import module (docs/design/76 sections 6.7 and 7): the session, decide, group decide and commit
/// routes under <c>/api/reimport/v1</c>. The host maps them. Without the re-import module this adapter is not loaded and the routes
/// answer 404, which is how a client knows to leave the pane out. It registers nothing but its health.
/// </summary>
public sealed class ReimportHttpComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["reimport"],
        Provides: ["feature:reimport-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for the re-import module: open sessions, session read, per-conflict and per-group decisions and commit.",
        Tags: ["portability", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ReimportHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
