using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Archive.Gc;

/// <summary>The archive-gc component (Feature): the GC and project archive sources. It registers no services yet; the feature's services are added here as they land.</summary>
public sealed class ArchiveGcComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "archive-gc",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:archive-gc"],
        Description: "Archive source adapters for GCs and projects: reads a GC log as archive records and archives a GC without deleting. No services yet; no owner entry point.",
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
