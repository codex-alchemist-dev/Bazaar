using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Setup.FirstRun.Postgres;

/// <summary>The setup-firstrun-postgres provider component. It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class SetupFirstRunPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "setup-firstrun-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // The first-run audit adapter writes through the audit log (IAuditLog), so this provider needs audit.
        DependsOn: ["audit"],
        Provides: ["setup-firstrun:provider:postgres"],
        Description: "Provider slot for the first-run setup wizard's Postgres step; registers no services yet.",
        Tags: ["data", "provider", "needs-review"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}
