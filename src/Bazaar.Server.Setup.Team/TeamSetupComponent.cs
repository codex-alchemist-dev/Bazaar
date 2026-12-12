using Bazaar.Server.Agents.Data;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Projects;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.Setup.Vault;
using Bazaar.Server.TalentPool;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// The optional team roster setup step (doc 45 section 1.15a, PROPOSED). Registers the <c>team.template</c> install setting and the
/// <c>team.roster</c> step. Off by default (template <c>none</c>); soft edges on the Talent Pool, the first-run ports, Projects and the audit log,
/// so a host missing one of them skips the step with a clear result rather than failing to start.
/// </summary>
public sealed class TeamSetupComponent : ICdaxModule
{
    /// <summary>The component id.</summary>
    public const string ModuleId = "setup-team";

    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["talent-pool", "projects", "agent-turns", "setup", "settings", "audit"],
        Provides: ["feature:setup-team"],
        EnabledByDefault: false,
        Description: "Optional setup wizard step that hires a starting roster of agents for the owner through the Talent Pool, and can wire agent task creation.",
        Tags: ["setup", "agents", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, TeamSetupSettingContribution>());
        services.AddSingleton<IToolGrantApprovalListener>(sp => new TeamHireCompleter(
            sp.GetService<ITalentPool>(),
            new TeamRosterState(() => configuration["Bazaar:Host:DataRoot"] ?? throw new InvalidOperationException("Bazaar:Host:DataRoot is not set.")),
            sp.GetService<IAuditLog>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IAgentRoleWriter>()));
        services.AddSingleton<ISetupStep>(sp =>
        {
            var pool = sp.GetService<ITalentPool>();
            var owner = sp.GetService<IFirstRunOwner>();
            var routes = sp.GetService<IDefaultAgentRoutes>();
            Func<string> dataRoot = () => configuration["Bazaar:Host:DataRoot"] ?? throw new InvalidOperationException("Bazaar:Host:DataRoot is not set.");
            var log = sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Bazaar.Server.Setup.Team");
            if (log is not null && (pool is null || owner is null || routes is null))
            {
                TeamSetupLog.MissingPorts(log, string.Join(", ", new[] { pool is null ? "ITalentPool" : null, owner is null ? "IFirstRunOwner" : null, routes is null ? "IDefaultAgentRoutes" : null }.Where(n => n is not null)));
            }

            return pool is null || owner is null || routes is null
                ? new UnavailableTeamSetupStep()
                : new TeamSetupStep(pool, owner, routes, new TeamRosterState(dataRoot), sp.GetService<ITalentToolGrantApproval>(), sp.GetService<IProjectStore>(), dataRoot, key => configuration[key] ?? DefaultVaultHostConfig.ReadValue(configuration["Bazaar:Host:DataRoot"] ?? string.Empty, key), sp.GetService<IAuditLog>(), sp.GetService<TimeProvider>(), log, sp.GetService<IAgentRoleWriter>());
        });
    }
}

/// <summary>Stands in for the team step when a port it needs is not registered: succeeds without hiring, and says why.</summary>
internal sealed class UnavailableTeamSetupStep : ISetupStep
{
    /// <inheritdoc />
    public string Id => TeamSetupStep.StepId;

    /// <inheritdoc />
    public int Order => TeamSetupStep.StepOrder;

    /// <inheritdoc />
    public Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var asked = plan.Settings.TryGetValue(TeamSetupSettings.TemplateName, out var e) && e.GetString() is { } slug && slug != TeamRosterTemplates.None;
        return Task.FromResult(asked
            ? new SetupStepResult(false, "The team roster needs the Talent Pool, the first-run seed and the gateway routes, and one is not installed. Nothing was hired.")
            : new SetupStepResult(true, "No team template requested."));
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
