using Bazaar.Contracts.Gateway;
using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmDisplay.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmDisplay.AgentTools;

/// <summary>
/// The <c>screen.capture</c> and <c>screen.input</c> agent tools as a Bazaar Component (docs/design/59, section 4). Both are soft
/// dependencies: the vm-display module supplies <see cref="IGuestDisplay"/> and the host supplies <see cref="IAgentDisplayTargets"/>.
/// When either is not registered when this component runs, no tool is registered and agents are simply not offered screen access.
/// The turn path collects every <see cref="ToolRegistration"/> and <see cref="ModelToolDefinition"/>, so nothing else wires them.
/// Policy entries (docs/design/15) belong to the host, which owns the policy types; until it adds them the policy engine fails closed.
/// </summary>
public sealed class VmDisplayAgentToolsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-display-agent-tools",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:vm-display-agent-tools"],
        // Soft: vm-display provides the display service and the host (for example vm-display-agent-targets) the agent display targets. Without
        // them this component offers nothing and the rest of the server is unaffected. Soft edges never set start order, so a provider of
        // IAgentDisplayTargets must register before this component runs; the host's composition test pins that order.
        SoftDependsOn: ["vm-display", "vm-display-agent-targets", "vm-display-gate", "origin-sets"],
        Description: "Adds the screen.capture and screen.input agent tools, offered only when agent display targets are available.",
        Tags: ["agents", "vm"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // Bind first so a bad setting fails at start even when the tools are not offered.
        ScreenToolsOptions options = ScreenToolsOptions.Bind(configuration);

        if (!services.Any(d => d.ServiceType == typeof(IGuestDisplay)) ||
            !services.Any(d => d.ServiceType == typeof(IAgentDisplayTargets)))
        {
            return;
        }

        services.AddSingleton(options);
        services.AddSingleton(sp => new ScreenCaptureTool(
            GuestDisplay(sp),
            sp.GetRequiredService<IAgentDisplayTargets>(),
            sp.GetRequiredService<ScreenToolsOptions>()));
        services.AddSingleton(sp => new ScreenInputTool(
            GuestDisplay(sp),
            sp.GetRequiredService<IAgentDisplayTargets>(),
            sp.GetRequiredService<ScreenToolsOptions>(),
            // A native size port the host registered wins; otherwise the display module's reader is used when it is there.
            sp.GetService<IDisplayNativeSize>() ?? (sp.GetService<IDisplayNativeSizeReader>() is { } reader ? new ReaderNativeSize(reader) : null)));

        services.AddSingleton(sp => new ToolRegistration(ScreenCaptureTool.ToolName, sp.GetRequiredService<ScreenCaptureTool>()));
        services.AddSingleton(sp => new ToolRegistration(ScreenInputTool.ToolName, sp.GetRequiredService<ScreenInputTool>()));
        // The origin-set hook (doc 59 section 5) asks this which screen calls are browser actions. Inert unless the hook is loaded.
        services.AddSingleton<Bazaar.Server.OriginSets.IBrowserToolClassifier>(sp => new ScreenBrowserToolClassifier(
            sp.GetRequiredService<IAgentDisplayTargets>(),
            sp.GetService<Bazaar.Server.VmDisplay.Gate.IBrowserSessionClassifier>(),
            sp.GetService<Bazaar.Server.OriginSets.IBrowserPageHostSource>()));
        services.AddSingleton(ScreenCaptureTool.Definition);
        services.AddSingleton(ScreenInputTool.Definition);
    }

    // The display service comes from vm-display (a soft dependency). The guard in AddServices registers these tools only when it is there,
    // so this lookup is reached only with the service present; a miss reports the part and fails the one tool, never the rest.
    private static IGuestDisplay GuestDisplay(IServiceProvider sp) =>
        sp.GetOptional<IGuestDisplay>(ManifestDefinition.Id, "screen")
        ?? throw new PartUnavailableException(new DegradedPart(ManifestDefinition.Id, "screen", [nameof(IGuestDisplay)]));
}
