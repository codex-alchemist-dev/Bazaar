using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Archive.Gc;

/// <summary>The archive-gc component (Feature). It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class ArchiveGcComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive-gc",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:archive-gc"],
        Description: "Garbage collection for the archive feature. Registers no services yet, so its cleanup rules are not in code.",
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
