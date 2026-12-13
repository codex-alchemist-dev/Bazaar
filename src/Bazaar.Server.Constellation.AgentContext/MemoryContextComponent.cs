using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Constellation.AgentContext;

/// <summary>
/// The agent memory context module (docs/design/06-agent-runtime.md "Context assembly", the Memory row; docs/design/constellation-memory-graph.md
/// "Retrieval operation"). It registers <see cref="MemoryContextSource"/>, which fills the Memory section of a turn from
/// <c>IMemoryContextService</c> in process. Constellation is a soft dependency: a host without the memory service gets an empty Memory section.
/// </summary>
public sealed class MemoryContextComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "memory-context",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "gc", "constellation", "constellation-postgres", "presence-sources"],
        Provides: ["feature:memory-context"],
        // The memory service (IMemoryContextService) and the GC context reader are resolved at read time; without them the source adds nothing.
        Description: "Adds relevant agent memory, with provenance, to the model context of an agent turn.",
        Tags: ["agents", "memory"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IContextSource, MemoryContextSource>(
            sp => new MemoryContextSource(sp, sp.GetService<ILogger<MemoryContextSource>>() ?? NullLogger<MemoryContextSource>.Instance)));
    }
}
