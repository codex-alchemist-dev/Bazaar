using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Setup.FirstRun;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.TeamChat;

/// <summary>
/// Agents start GCs and hand work over in plain sight (docs/design/93, section 10 [PROPOSED]; docs/design/12, "Hand-off between agents" [PROPOSED]).
/// Registers <c>gc.start</c>, <c>gc.ping</c> and <c>kanban.hand_off</c>. It holds no tables and no wake reason: every tool posts a visible
/// message through the ordinary agent post path. Off in behaviour until <c>Bazaar:TeamChat:Enabled</c> is true.
/// </summary>
public sealed class TeamChatComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "team-chat",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:team-chat"],
        SoftDependsOn: ["agent-turns", "gc", "gc-ping", "kanban", "ryusei-intake"],
        Description: "Lets agents start chats with teammates and hand cards over with a visible ping and attachment.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new TeamChatOptions();
        configuration.GetSection(TeamChatOptions.SectionName).Bind(options);
        services.TryAddSingleton(options);
        if (!options.Enabled || options.Mode == TeamChatMode.Off)
        {
            return;
        }

        services.TryAddSingleton(sp => new StartLedger(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        // Tools are offered only where the pieces they need exist; a host without the post sink, mention directory or board offers none.
        // Every collaborator is optional: a host that lacks one still starts, and the tool answers `unavailable` (docs/design/BAZAAR-COMPONENTS.md, section 4.3).
        services.AddSingleton(sp => new TeamChatPoster(sp.GetService<IAgentPinger>(), sp.GetRequiredService<TeamChatOptions>()));

        var hourly = new RateRule(Math.Max(1, options.MaxPostsPerAgentPerHour), TimeSpan.FromHours(1));
        services.AddSingleton(new ToolCapability(TeamChatTools.Start, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor, new RateRule(Math.Max(1, options.MaxGcsPerAgentPerDay), TimeSpan.FromDays(1))));
        services.AddSingleton(new ToolCapability(TeamChatTools.Ping, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor, hourly));
        services.AddSingleton(new ToolCapability(TeamChatTools.HandOff, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor, hourly));
        services.AddSingleton(GcStartTool.Definition);
        services.AddSingleton(GcPingTool.Definition);
        services.AddSingleton(KanbanHandOffTool.Definition);
        services.AddSingleton(sp => new ToolRegistration(TeamChatTools.Start, new GcStartTool(
            sp.GetService<IGcEnsurer>(), sp.GetService<IFirstRunOwner>(), sp.GetService<IAgentStore>(),
            sp.GetService<IIntakeObjectives>(), sp.GetService<TaskService>(), sp.GetRequiredService<TeamChatPoster>(),
            sp.GetService<IAgentHandleAssigner>(), sp.GetRequiredService<StartLedger>(), sp.GetRequiredService<TeamChatOptions>(), sp.GetService<TimeProvider>() ?? TimeProvider.System)));
        services.AddSingleton(sp => new ToolRegistration(TeamChatTools.Ping, new GcPingTool(sp.GetRequiredService<TeamChatPoster>(), sp.GetService<TaskService>())));
        services.AddSingleton(sp => new ToolRegistration(TeamChatTools.HandOff, new KanbanHandOffTool(sp.GetService<TaskService>(), sp.GetRequiredService<TeamChatPoster>())));
    }
}
