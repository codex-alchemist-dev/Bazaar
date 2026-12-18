using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Coding.GuestTools;

/// <summary>
/// The host side of the in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command"; mechanics PROPOSED): registers
/// <see cref="IGuestToolCallHandler"/>, which the guest channels hand every <c>toolCall</c> frame to. Without the guest transport, the
/// running-turn index, the step store or the dispatcher the handler is not registered and the channels refuse every call.
/// </summary>
public sealed class CodingGuestToolsComponent : ICdaxModule
{
    private const string _module = "coding-guest-tools";

    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: _module,
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        SoftDependsOn: ["vm-transport", "agent-turns"],
        Provides: ["feature:coding-guest-tools"],
        Description: "Runs the in-VM bazaar command's tool calls as steps of the agent's running turn, through the same tool dispatcher.",
        Tags: ["coding", "vm", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingletonOrNull<IGuestToolCallHandler>(
            _module,
            "vm-command",
            [typeof(IGuestChannelDirectory), typeof(IRunningTurnIndex), typeof(ITurnStepStore), typeof(IToolDispatcher)],
            sp => new VmCommandToolCallHandler(
                sp.GetRequiredService<IGuestChannelDirectory>(),
                sp.GetRequiredService<IRunningTurnIndex>(),
                sp.GetRequiredService<ITurnStepStore>(),
                sp.GetRequiredService<IToolDispatcher>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetService<IAgentWakeGate>(),
                sp.GetService<IAuditLog>()));
    }
}
