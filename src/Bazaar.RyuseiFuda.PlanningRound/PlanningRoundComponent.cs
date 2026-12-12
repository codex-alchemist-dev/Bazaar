using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.PlanningRound;

/// <summary>
/// The standing planning round (docs/design/38, "Planning round" [PROPOSED]; docs/design/12, "Agent task creation (intake)"). It holds no tables
/// and no tool, and does nothing until <c>Bazaar:Planning:Enabled</c> is true and <c>Bazaar:Ryusei:ProjectId</c> is set (the Ryusei agent
/// directory exists only then).
/// </summary>
public sealed class PlanningRoundComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-planning",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["ryusei"],
        Provides: ["feature:ryusei-planning"],
        SoftDependsOn: ["agent-turns", "ryusei-intake", "kanban"],
        Description: "Keeps one work-hours interval trigger (new GC) for the planner role so the company plans its own board.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new PlanningOptions();
        configuration.GetSection(PlanningOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton<IPlanningWorld>(sp => new PlanningWorld(
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IRyuseiTriggerStore>(),
            sp.GetRequiredService<IRyuseiAgentDirectory>(),
            sp.GetRequiredService<RyuseiTriggerService>(),
            sp.GetService<ISettingStore>()));
        services.TryAddSingleton(sp => new PlanningPass(sp.GetRequiredService<IPlanningWorld>(), sp.GetRequiredService<PlanningOptions>(), TimeProvider.System));
        services.AddHostedServiceOrIdle(
            "ryusei-planning", "pass",
            [typeof(IAgentStore), typeof(IRyuseiTriggerStore), typeof(IRyuseiAgentDirectory), typeof(RyuseiTriggerService)],
            sp => new PlanningService(sp.GetRequiredService<PlanningPass>(), sp.GetRequiredService<PlanningOptions>(), sp.GetRequiredService<ILogger<PlanningService>>()));
    }
}

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class PlanningService(PlanningPass pass, PlanningOptions options, ILogger<PlanningService> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Information, Message = "The planning round is on (every {Every}, planner role {Role}).")]
    private partial void LogOn(TimeSpan every, string role);

    [LoggerMessage(Level = LogLevel.Information, Message = "Planning trigger {Outcome}.")]
    private partial void LogOutcome(PlanningOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Planning pass failed; it runs again next interval.")]
    private partial void LogFailed(Exception ex);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogOn(options.Every, options.PlannerRole);
        using var timer = new PeriodicTimer(options.PassInterval);
        var last = PlanningOutcome.NoPlanner;
        do
        {
            try
            {
                var outcome = await pass.RunAsync(stoppingToken).ConfigureAwait(false);
                if (outcome is PlanningOutcome.Created or PlanningOutcome.Refused && outcome != last)
                {
                    LogOutcome(outcome);
                }

                last = outcome;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogFailed(ex);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
