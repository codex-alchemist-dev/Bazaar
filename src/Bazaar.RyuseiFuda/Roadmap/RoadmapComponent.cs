using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.Roadmap;

/// <summary>
/// The objective roadmap (doc 38, Layer 3) as a Bazaar Component. Registers <see cref="RoadmapSnapshotService"/>, which reads
/// the Vault index and the kanban task tables through <see cref="IRoadmapStore"/>. It depends on <c>vault</c> (the
/// documents) and <c>kanban</c> (the task links and states).
/// </summary>
/// <remarks>
/// The component's SQL (migration <c>roadmap/0001</c>, views only) stays in <c>Data/Sql/roadmap/</c> of <c>Bazaar.Server</c>. That file has been applied
/// on live databases, and the runner refuses a recorded migration whose file is gone, so it cannot move to another namespace.
/// The component therefore has no migration folder of its own: its id is <c>ryusei-roadmap</c> as doc 38 names it.
/// </remarks>
public sealed class RoadmapComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-roadmap",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vault", "kanban"],
        Provides: ["feature:ryusei-roadmap"],
        Description: "RyuseiFuda roadmap layer. Provides roadmap views over the planned work, stored as SQL views.",
        Tags: ["company", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The IRoadmapStore comes from the storage provider (Bazaar.RyuseiFuda.Postgres).
        services.TryAddSingleton<RoadmapSnapshotService>();
    }
}
