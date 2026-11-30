using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CodingRunner;

/// <summary>The coding-runner component (Feature). It registers no services; <see cref="CodingRunnerModule"/> composes the tool runner.</summary>
public sealed class CodingRunnerComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "coding-runner",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["coding-permissions", "coding-git"],
        SoftDependsOn: ["agent-turns", "coding-edit", "coding-review", "coding-store", "coding-workspace", "repomap", "subagents", "verification"],
        Provides: ["coding-runner:tools"],
        // Soft: each tool whose service is missing answers "unavailable" (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        Description: "Tool runner for agent coding. Dispatches coding tools through the permission and git ports.",
        Tags: ["coding", "agents"]);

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
