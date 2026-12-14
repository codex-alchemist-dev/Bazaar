using Bazaar.Server.GcPing;
using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>
/// Re-wakes the owner of a stalled In progress card (docs/design/12, "Resume of stalled In progress cards" [PROPOSED]; docs/design/06,
/// "Wake model"). It holds no tables and no tools, and does nothing until <c>Bazaar:Revive:Enabled</c> is true.
/// </summary>
public sealed class ReviveComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-resume",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-resume"],
        SoftDependsOn: ["agent-turns", "gc", "gc-ping"],
        Description: "Re-wakes the owner of an In progress card that has no queued or running wake, after an idle gap, with caps.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new ReviveOptions();
        configuration.GetSection(ReviveOptions.SectionName).Bind(options);
        options.Validate();
        if (!options.Enabled)
        {
            services.TryAddSingleton(options);
            return;
        }

        // Doc 06 / doc 13: a resume is one wake and sits inside the guard's total beside the Skimmer's scored wakes.
        var guard = new LoopGuardOptions();
        configuration.GetSection(LoopGuardOptions.SectionName).Bind(guard);
        var clamped = options.ClampToGuard(guard.WakesPerHour, guard.ScoredWakesPerHour);
        services.TryAddSingleton(options);
        services.AddSingleton(new ReviveGuardNotice(clamped, options.MaxResumesPerAgentPerHour));

        services.AddSingleton<IContextSource>(sp => new ReviveContextSource(sp.GetRequiredService<TaskService>(), TimeProvider.System));
        services.TryAddSingleton<IReviveWorld>(sp => new ReviveWorld(
            sp.GetRequiredService<TaskService>(),
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetService<IAgentWakeGate>(),
            sp.GetRequiredService<ReviveOptions>().MaxCardsPerPass));
        services.TryAddSingleton(sp => new RevivePass(sp.GetRequiredService<IReviveWorld>(), sp.GetRequiredService<ReviveOptions>(), TimeProvider.System, sp.GetRequiredService<IReviveLedger>(), sp.GetService<ICardOfferExclusions>(),
            sp.GetService<IReviveNotices>() ?? (sp.GetService<IGcPinger>() is { } pinger ? new GcReviveNotices(pinger, sp.GetRequiredService<IAgentStore>()) : null)));
        services.AddHostedServiceOrIdle(
            "ryusei-resume", "pass",
            [typeof(TaskService), typeof(IBoardDirectoryReader), typeof(IAgentStore), typeof(IInboxStore), typeof(IReviveLedger)],
            sp => new ReviveService(sp.GetRequiredService<RevivePass>(), sp.GetRequiredService<ReviveOptions>(), sp.GetRequiredService<ILogger<ReviveService>>(), sp.GetRequiredService<ReviveGuardNotice>()));
    }
}

/// <summary>Whether the per-agent resume cap was lowered to fit the loop guard's wake total, and to what.</summary>
public sealed record ReviveGuardNotice(bool Clamped, int MaxResumesPerAgentPerHour);

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class ReviveService(RevivePass pass, ReviveOptions options, ILogger<ReviveService> logger, ReviveGuardNotice notice) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Revive wakes per agent per hour lowered to {Cap} to leave the Skimmer's scored wakes their cap inside the guard's wake total.")]
    private partial void LogClamped(int cap);

    [LoggerMessage(Level = LogLevel.Information, Message = "Resume of stalled In progress cards is on (every {Interval}, idle gap {Gap}).")]
    private partial void LogOn(TimeSpan interval, TimeSpan gap);

    [LoggerMessage(Level = LogLevel.Information, Message = "Revive pass: {Revived} card(s) re-woken, {Reassigned} handed back to Ready, {Tracked} tracked.")]
    private partial void LogPass(int revived, int reassigned, int tracked);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revive pass failed; it runs again next interval.")]
    private partial void LogFailed(Exception ex);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (notice.Clamped)
        {
            LogClamped(notice.MaxResumesPerAgentPerHour);
        }

        LogOn(options.PassInterval, options.IdleGap);
        using var timer = new PeriodicTimer(options.PassInterval);
        do
        {
            try
            {
                var r = await pass.RunAsync(stoppingToken).ConfigureAwait(false);
                if (r.Revived + r.Reassigned > 0)
                {
                    LogPass(r.Revived, r.Reassigned, r.Tracked);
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
