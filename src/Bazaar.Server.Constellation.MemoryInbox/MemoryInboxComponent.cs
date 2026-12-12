using Bazaar.Host.Endpoints;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Modules.Health;
using Bazaar.Erasure.Abstractions;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.WorkLife;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Constellation.MemoryInbox;

/// <summary>
/// The review inbox, the dreaming pass and the owner's tombstone erase (docs/design/08-memory-system.md sections 7.4 to 7.6, PROPOSED). The held
/// candidates live in the Constellation Postgres provider; this module holds the owner's routes, the decision and erase logic and the dreaming pass the
/// memory loop worker runs after consolidation. Everything it does is also said as a message in the agent's home GC.
/// </summary>
public sealed class MemoryInboxComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "memory-inbox",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["constellation", "constellation-postgres", "memory-tools", "work-life-handover", "http-auth", "audit", "gateway", "erasure"],
        Provides: ["feature:memory-inbox"],
        Description: "Owner review of model-proposed memory changes, the dreaming pass that proposes them, and the owner's tombstone erase of an agent's memory.",
        Tags: ["agents", "memory", "http"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(MemoryInboxOptions.Read(configuration));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InboxService>(sp => new InboxService(
            sp.GetRequiredService<IMemoryInboxStore>(),
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetRequiredService<IAgentHomeGcPoster>(),
            sp.GetService<IAuditLog>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<MemoryEraser>(sp => new MemoryEraser(
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetRequiredService<IMemoryInboxStore>(),
            sp.GetRequiredService<IAgentHomeGcPoster>(),
            sp.GetService<IAuditLog>(),
            sp.GetService<ILegalHoldScopeReader>(),
            sp.GetRequiredService<MemoryInboxOptions>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IMemoryDreamingPass>(sp => new DreamingPass(
            sp.GetService<Bazaar.Server.Gateway.IModelGateway>(),
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetRequiredService<IMemoryInboxStore>(),
            sp.GetRequiredService<InboxService>(),
            sp.GetRequiredService<IAgentHomeGcPoster>(),
            sp.GetRequiredService<MemoryInboxOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<DreamingPass>>()));
        services.AddSingleton<IModuleEndpoints, MemoryInboxEndpoints>();
    }
}

internal sealed class MemoryInboxEndpoints : IModuleEndpoints
{
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarMemoryInbox(route => route.RequireBazaarAuth());
    }
}
