using Bazaar.CodeGraph;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Constellation.GraphRetrieval;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodeGraph;

/// <summary>
/// The code project graph as a Bazaar Component (docs/design/code-project-graph.md): file nodes with reference edges for each
/// configured project, and the <c>code_blast_radius</c> agent tool over the Constellation graph kernel. It is its own graph scope and
/// registers no Constellation contributor, so the Vault screen is unchanged. Without <c>Bazaar:CodeGraph:Projects</c> it registers nothing.
/// </summary>
public sealed class CodeGraphComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "code-graph",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "constellation", "constellation.graph-retrieval.cpu"],
        Provides: ["feature:code-graph"],
        Description: "Graphs the files of a code project with their references and tells agents the blast radius of a change.",
        Tags: ["constellation", "agents", "code"]);

    /// <summary>Policy entry (doc 15): a read of the working tree's structure, no content returned.</summary>
    public static IReadOnlyList<ToolCapability> Capabilities { get; } =
    [
        new(CodeGraphToolNames.BlastRadius, ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor, new RateRule(300, TimeSpan.FromHours(1))),
    ];

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = CodeGraphSettings.From(configuration);
        if (settings.Projects.Count == 0)
        {
            return;
        }

        services.TryAddSingleton(settings);
        services.TryAddSingleton<ICodeProjectRoots>(new ConfiguredProjectRoots(settings));
        services.TryAddSingleton<ICodeGraphProvider>(sp => new CodeGraphBuilder(settings, sp.GetRequiredService<ICodeProjectRoots>()));
        // The kernel is optional: a host without the Constellation starts, and the tool answers that the engine is unavailable.
        services.TryAddSingleton<IBlastRadiusService>(sp => new BlastRadiusService(
            sp.GetRequiredService<ICodeGraphProvider>(), sp.GetService<IGraphKernel>(), settings));
        services.AddSingleton(sp => new ToolRegistration(CodeGraphToolNames.BlastRadius, new CodeBlastRadiusTool(sp.GetRequiredService<IBlastRadiusService>(), settings)));
        services.AddSingleton(CodeBlastRadiusTool.Definition);
        foreach (var capability in Capabilities)
        {
            services.AddSingleton(capability);
        }
    }
}
