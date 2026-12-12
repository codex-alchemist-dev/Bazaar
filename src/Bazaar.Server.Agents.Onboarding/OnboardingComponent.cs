using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Setup.FirstRun;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>
/// Onboarding of hired agents (docs/design/06, "Onboarding of hired agents" [PROPOSED]). A hire moves to Onboarding, takes one tool-less wake in
/// which it introduces itself in its home GC, and then becomes Active and eligible for cards. It holds no tables and no tools.
/// </summary>
public sealed class OnboardingComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "agent-onboarding",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "gc", "kanban", "ryusei-intake", "talent-pool"],
        Provides: ["feature:agent-onboarding"],
        Description: "A hired agent introduces itself in its home GC before it takes cards.",
        Tags: ["agents", "company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new OnboardingOptions();
        configuration.GetSection(OnboardingOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton<IOnboardingBrief>(sp => new OnboardingBrief(
            sp.GetService<IIntakeObjectives>(), sp.GetService<TaskService>(), sp.GetService<IBoardDirectoryReader>()));
        services.AddSingleton<IContextSource>(sp => new OnboardingContextSource(sp.GetRequiredService<IOnboardingBrief>(), sp.GetRequiredService<OnboardingOptions>()));
        services.AddSingleton<ITurnReplyTarget, OnboardingReplyTarget>();

        services.TryAddSingleton(sp => new HireOnboarding(
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetService<IGcEnsurer>(),
            sp.GetService<IFirstRunOwner>(),
            sp.GetService<ILogger<HireOnboarding>>()));
        services.TryAddSingleton<IHireOnboarding>(sp => sp.GetRequiredService<HireOnboarding>());
        services.TryAddSingleton(sp => new OnboardingPass(
            sp.GetRequiredService<IAgentStore>(), sp.GetRequiredService<IInboxStore>(), sp.GetRequiredService<HireOnboarding>(), sp.GetService<ILogger<OnboardingPass>>()));
        services.AddHostedServiceOrIdle(
            "agent-onboarding", "pass",
            [typeof(IAgentStore), typeof(IInboxStore)],
            sp => new OnboardingService(sp.GetRequiredService<OnboardingPass>(), sp.GetRequiredService<OnboardingOptions>(), sp.GetRequiredService<ILogger<OnboardingService>>()));
    }
}

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed class OnboardingService(OnboardingPass pass, OnboardingOptions options, ILogger<OnboardingService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.PassInterval);
        do
        {
            try
            {
                var r = await pass.RunAsync(stoppingToken).ConfigureAwait(false);
                if (r.Activated + r.Requeued > 0)
                {
                    OnboardingLog.Pass(logger, r.Activated, r.Requeued);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                OnboardingLog.PassFailed(logger, ex);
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
