using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.Dispatch;

/// <summary>
/// Offers unassigned Ready cards to one eligible idle agent at a time (docs/design/12, "Dispatch of unassigned Ready cards" [PROPOSED];
/// docs/design/06, "Wake model"). It holds no tables and no tools, and does nothing until <c>Bazaar:Dispatch:Enabled</c> is true.
/// </summary>
public sealed class DispatchComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-dispatch",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-dispatch"],
        SoftDependsOn: ["agent-turns", "gc"],
        Description: "Offers unassigned Ready board cards to one eligible idle agent at a time, with backoff and caps.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new DispatchOptions();
        configuration.GetSection(DispatchOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton<IDispatchWorld>(sp => new DispatchWorld(
            sp.GetRequiredService<TaskService>(),
            sp.GetRequiredService<IBoardDirectoryReader>(),
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IGcMembershipSource>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetService<IAgentWakeGate>()));
        services.TryAddSingleton(sp => new DispatchPass(sp.GetRequiredService<IDispatchWorld>(), sp.GetRequiredService<DispatchOptions>(), TimeProvider.System));
        services.AddHostedServiceOrIdle(
            "ryusei-dispatch", "pass",
            [typeof(TaskService), typeof(IBoardDirectoryReader), typeof(IAgentStore), typeof(IGcMembershipSource), typeof(IInboxStore)],
            sp => new DispatchService(sp.GetRequiredService<DispatchPass>(), sp.GetRequiredService<DispatchOptions>(), sp.GetRequiredService<ILogger<DispatchService>>()));
    }
}

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class DispatchService(DispatchPass pass, DispatchOptions options, ILogger<DispatchService> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Dispatch of unassigned Ready cards is on (every {Interval}).")]
    private partial void LogOn(TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dispatch pass: {Offered} offered, {Withdrawn} withdrawn, {Claimed} claimed.")]
    private partial void LogPass(int offered, int withdrawn, int claimed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dispatch pass failed; it runs again next interval.")]
    private partial void LogFailed(Exception ex);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogOn(options.PassInterval);
        using var timer = new PeriodicTimer(options.PassInterval);
        do
        {
            try
            {
                var r = await pass.RunAsync(stoppingToken).ConfigureAwait(false);
                if (r.Offered + r.Withdrawn + r.Claimed > 0)
                {
                    LogPass(r.Offered, r.Withdrawn, r.Claimed);
                }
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
