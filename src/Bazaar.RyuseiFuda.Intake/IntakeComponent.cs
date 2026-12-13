using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.RyuseiFuda.Intake;

/// <summary>
/// Agent task creation (docs/design/12, "Agent task creation (intake)" [PROPOSED]; docs/design/38, "Who changes the roadmap"). Registers the
/// <c>kanban.create_task</c> tool and the objective proposer. It holds no tables; cards are written through <see cref="TaskService"/>.
/// The tool and proposer are offered only when <c>Bazaar:Intake:ProjectId</c> is set.
/// </summary>
public sealed class IntakeComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-intake",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-intake"],
        SoftDependsOn: ["ryusei-roadmap"],
        Description: "Lets agents create their own board cards under limits, tied to roadmap objectives, with an objective proposer.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new IntakeOptions();
        configuration.GetSection(IntakeOptions.SectionName).Bind(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IIntakeObjectives>(sp => sp.GetService<RoadmapSnapshotService>() is { } roadmap
            ? new RoadmapIntakeObjectives(roadmap, sp.GetRequiredService<IntakeOptions>())
            : new NoObjectives());

        if (options.ProjectId is null || options.Mode == IntakeMode.Off)
        {
            return;
        }

        // Policy (doc 15): autonomous with notice from an actor session, like kanban.transition; the quota caps a runaway agent.
        services.AddSingleton(new ToolCapability(
            KanbanCreateTaskTool.ToolName, ToolTier.AutonomousWithNotice, CapabilityClass.Exec, SessionRoles.Actor,
            new RateRule(Math.Max(1, options.MaxPerAgentPerHour), TimeSpan.FromHours(1))));
        services.AddSingleton(KanbanCreateTaskTool.Definition);
        services.TryAddSingleton<KanbanCreateTaskTool>(sp => new KanbanCreateTaskTool(
            sp.GetRequiredService<TaskService>(), sp.GetRequiredService<IIntakeObjectives>(), sp.GetRequiredService<IntakeOptions>(), sp.GetService<IRyuseiAgentDirectory>()));
        services.AddSingleton(sp => new ToolRegistration(KanbanCreateTaskTool.ToolName, sp.GetRequiredService<KanbanCreateTaskTool>()));
        services.AddSingleton<IContextSource>(sp => new ObjectiveProposerContextSource(sp.GetRequiredService<IIntakeObjectives>(), sp.GetRequiredService<IntakeOptions>()));
    }

    private sealed class NoObjectives : IIntakeObjectives
    {
        public Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<IntakeObjective>>([]);
    }
}
