using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>
/// The editable working context of an agent turn (docs/design/06 "Harness profiles" item 4; docs/design/17 "Working context", PROPOSED). The
/// turn keeps its history as one agent-private working note in Constellation memory; the agent reads and rewrites it with <c>context.read</c> and
/// <c>context.replace</c>, and the host checks an edit before the next model call. The tools reach a turn only through its tool grants.
/// </summary>
public sealed class SelfContextComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-self-context",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "constellation", "memory-tools"],
        Provides: ["feature:agent-self-context"],
        Description: "Lets an agent read, rewrite and prune its own working history, kept as a private working note in Constellation memory.",
        Tags: ["agents", "memory"]);

    /// <summary>Policy entries (doc 15). The tools touch only the calling agent's own turn.</summary>
    public static IReadOnlyList<ToolCapability> Capabilities { get; } =
    [
        new(SelfContextToolNames.Read, ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor, new RateRule(600, TimeSpan.FromHours(1))),
        new(SelfContextToolNames.Replace, ToolTier.Autonomous, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(300, TimeSpan.FromHours(1))),
    ];

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new SelfContextOptions();
        configuration.GetSection(SelfContextOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
            return;

        services.TryAddSingleton<SelfContextRegistry>();
        // The memory service exists only when the Vault is configured; without it the context stays in process and no note is written.
        services.TryAddSingleton<ISelfContextHost>(sp => new SelfContextHost(
            sp.GetRequiredService<SelfContextRegistry>(),
            options,
            () => new WorkingNoteMirror(
                () => sp.GetService<MemoryToolService>(),
                sp.GetService<ISessionTaintReader>(),
                options,
                sp.GetService<ILoggerFactory>()?.CreateLogger<WorkingNoteMirror>() ?? NullLogger<WorkingNoteMirror>.Instance)));

        AddTool(services, SelfContextToolNames.Read, ContextReadTool.Definition, sp => new ContextReadTool(sp.GetRequiredService<SelfContextRegistry>()));
        AddTool(services, SelfContextToolNames.Replace, ContextReplaceTool.Definition, sp => new ContextReplaceTool(sp.GetRequiredService<SelfContextRegistry>()));
        foreach (var capability in Capabilities)
            services.AddSingleton(capability);
    }

    private static void AddTool(IServiceCollection services, string name, ModelToolDefinition definition, Func<IServiceProvider, ITool> create)
    {
        services.AddSingleton(sp => new ToolRegistration(name, create(sp)));
        services.AddSingleton(definition);
    }
}
