using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Setup.Storage;

/// <summary>The setup-storage feature component. It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class SetupStorageComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "setup-storage",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["setup:storage"],
        Description: "Storage slot for the server setup feature; registers no services yet.",
        Tags: ["storage", "needs-review"]);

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
