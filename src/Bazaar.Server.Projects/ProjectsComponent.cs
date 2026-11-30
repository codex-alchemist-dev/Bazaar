using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Projects;

/// <summary>
/// Projects and membership (docs/design/93-projects-and-membership.md) as a Bazaar Component. Binds the <see cref="ProjectsOptions"/> from
/// <c>Bazaar:Projects</c>. The Postgres <see cref="IProjectMembership"/> and <see cref="IProjectStore"/> live in <c>Bazaar.Server.Projects.Postgres</c>
/// (<c>AddProjectsPostgres</c>), and its <c>projects</c> migrations are embedded there too.
/// </summary>
public sealed class ProjectsComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "projects";

    /// <summary>The manifest: needs the audit log (every write is audited).</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "projects",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:projects"],
        Description: "Projects and membership: which agents and humans belong to each project, with settings bound from the Projects options.",
        Tags: ["company", "platform"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(ProjectsOptions.Read(configuration.GetSection(ProjectsOptions.SectionName)));
    }
}
