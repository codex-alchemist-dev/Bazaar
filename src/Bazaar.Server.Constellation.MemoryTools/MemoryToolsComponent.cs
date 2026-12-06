using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.Vault.Access;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>
/// The agent-facing memory tools (docs/design/08-memory-system.md section 2: <c>memory_store</c>, <c>memory_retrieve</c>,
/// <c>memory_update</c>, <c>memory_deprecate</c>; docs/design/19-constellation-and-git-solar-system.md "Agent memory governance"). It is
/// the write path that turns an agent turn into Vault notes and, through the graph sink the host installs on <c>IMemoryBatchSink</c>,
/// into Constellation graph rows. The tools are offered to a turn only through its tool grants, so an agent without the grant cannot call them.
/// </summary>
/// <remarks>
/// Configuration: <c>Memory:Batch:IdleSeconds</c> (default 30), <c>Memory:Batch:MaxWrites</c> (default 20), <c>Memory:Batch:TickSeconds</c>
/// (default 5). The spool is the Postgres table <c>constellation_memory_spool</c>.
/// </remarks>
public sealed class MemoryToolsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "memory-tools",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "constellation", "constellation-postgres"],
        Provides: ["feature:memory-tools"],
        Description: "Gives agents the memory_store, memory_retrieve, memory_update and memory_deprecate tools over the Vault, and commits their writes in batches.",
        Tags: ["agents", "memory"]);

    /// <summary>Policy entries (doc 15). Memory notes are the agent's own area, so the tools run without a notice; the write tools are rate limited.</summary>
    public static IReadOnlyList<ToolCapability> Capabilities { get; } =
    [
        new(MemoryToolNames.Store, ToolTier.Autonomous, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(120, TimeSpan.FromHours(1))),
        new(MemoryToolNames.Update, ToolTier.Autonomous, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(120, TimeSpan.FromHours(1))),
        new(MemoryToolNames.Deprecate, ToolTier.Autonomous, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(60, TimeSpan.FromHours(1))),
        new(MemoryToolNames.Retrieve, ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor, new RateRule(300, TimeSpan.FromHours(1))),
    ];

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The tools write through the memory vault, which exists only when Memory:Vault:RepoPath is set (ConstellationComponent.Memory).
        // Without it the module registers nothing, so the host starts and agents simply have no memory tools (BAZAAR-COMPONENTS 4.3).
        if (configuration["Memory:Vault:RepoPath"] is not { Length: > 0 })
        {
            return;
        }

        var idle = Number(configuration, "Memory:Batch:IdleSeconds", 30);
        var max = Number(configuration, "Memory:Batch:MaxWrites", 20);
        var tick = Number(configuration, "Memory:Batch:TickSeconds", 5);

        services.TryAddSingleton(TimeProvider.System);
        // The durable spool comes from the Postgres provider (AddMemoryGraphProjection); without it the tools fail at first use, not silently.
        services.TryAddSingleton<IMemoryAccessLog, LoggingMemoryAccessLog>();
        // Every service is resolved at first use, so the host-level registrations that follow the components (the graph sink on
        // IMemoryBatchSink, the Vault access rules) are all in place by then.
        services.TryAddSingleton(sp => new MemoryWriteQueueRegistry(
            sp.GetRequiredService<IMemoryBatchSink>(), sp.GetRequiredService<IMemorySpool>(), sp.GetRequiredService<TimeProvider>(), idle, max));
        services.TryAddSingleton(sp => new MemoryToolService(
            sp.GetRequiredService<IMemoryVault>(),
            sp.GetRequiredService<MemoryWriteQueueRegistry>(),
            sp.GetService<IVaultAccess>() ?? new VaultPathAccess(new StaticProjectMembership(new Dictionary<string, ProjectMembers>())),
            sp.GetRequiredService<IMemoryAccessLog>(),
            sp.GetRequiredService<TimeProvider>()));

        AddTool(services, MemoryToolNames.Store, MemoryStoreTool.Definition, sp => new MemoryStoreTool(sp.GetRequiredService<MemoryToolService>(), sp.GetService<ISessionTaintReader>()));
        AddTool(services, MemoryToolNames.Retrieve, MemoryRetrieveTool.Definition, sp => new MemoryRetrieveTool(sp.GetRequiredService<MemoryToolService>(), sp.GetService<ISessionTaintReader>()));
        AddTool(services, MemoryToolNames.Update, MemoryUpdateTool.Definition, sp => new MemoryUpdateTool(sp.GetRequiredService<MemoryToolService>(), sp.GetService<ISessionTaintReader>()));
        AddTool(services, MemoryToolNames.Deprecate, MemoryDeprecateTool.Definition, sp => new MemoryDeprecateTool(sp.GetRequiredService<MemoryToolService>(), sp.GetService<ISessionTaintReader>()));
        foreach (var capability in Capabilities)
        {
            services.AddSingleton(capability);
        }

        services.AddHostedService(sp => new MemorySpoolReplay(
            sp.GetRequiredService<IMemorySpool>(),
            sp.GetRequiredService<MemoryWriteQueueRegistry>(),
            sp.GetService<ILogger<MemorySpoolReplay>>() ?? NullLogger<MemorySpoolReplay>.Instance));
        services.AddHostedService(sp => new MemoryBatchFlusher(
            sp.GetRequiredService<MemoryToolService>(),
            TimeSpan.FromSeconds(tick),
            sp.GetService<ILogger<MemoryBatchFlusher>>() ?? NullLogger<MemoryBatchFlusher>.Instance));
    }

    private static void AddTool(IServiceCollection services, string name, Bazaar.Contracts.Gateway.ModelToolDefinition definition, Func<IServiceProvider, ITool> create)
    {
        services.AddSingleton(sp => new ToolRegistration(name, create(sp)));
        services.AddSingleton(definition);
    }

    private static int Number(IConfiguration configuration, string key, int fallback) =>
        configuration[key] is { Length: > 0 } text
            ? int.TryParse(text, out var value) && value is >= 1 and <= 86_400
                ? value
                : throw new InvalidOperationException($"{key} must be a whole number from 1 to 86400.")
            : fallback;
}
