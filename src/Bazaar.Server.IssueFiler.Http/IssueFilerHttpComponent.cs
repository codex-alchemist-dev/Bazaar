using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.IssueFiler.Http;

/// <summary>
/// The client-facing adapter of the Issue Filer module (docs/design/70 section 12, Holds view): list the pending holds, approve one, reject one,
/// under <c>/api/issuefiler/v1</c>. The host maps them. Without the Issue Filer module this adapter is not loaded and the routes answer 404,
/// which is how a client knows to leave the pane out. It registers nothing but its health.
/// </summary>
public sealed class IssueFilerHttpComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["issue-filer"],
        Provides: ["feature:issue-filer-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for the Issue Filer module: list pending holds, approve or reject one.",
        Tags: ["issues", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, IssueFilerHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
