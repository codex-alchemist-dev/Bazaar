using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DatabaseConnection.Setup;

/// <summary>
/// The apply step for the plan's <c>database</c> section (doc 42 section 6.8, PROPOSED). Optional: without it a plan that names the
/// database section is held as unapplied, which is the honest outcome for a host that cannot verify its database.
/// </summary>
public sealed class DatabaseConnectionSetupComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "database-connection-setup",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["database-connection"],
        Provides: ["setup:database"],
        Description: "Setup apply step database.connection: opens the host's database through the connection source and checks the plan's PostgreSQL major.",
        Tags: ["setup", "data"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<DatabaseConnectionStep>();
        services.AddSingleton<Cdax.Setup.ISetupStep>(sp => sp.GetRequiredService<DatabaseConnectionStep>());
    }
}
