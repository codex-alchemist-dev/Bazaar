using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Alerts;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>
/// Calls an agent in when a red alert repeats unanswered (docs/design/09, "Red-alert call-in" [PROPOSED, owner 2026-12-12]). Holds no
/// tables. It reads repeat counts from the Alerts module, writes one <c>alert_callin</c> wake through <see cref="IInboxStore"/>, and lifts
/// the off-shift rest for that agent only until the alert is closed or the turn is done. Off until <c>Bazaar:WorkLife:AlertCallIn:Enabled</c>.
/// </summary>
public sealed class CallInComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-alert-callin",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["alerts"],
        Provides: ["feature:work-life-alert-callin"],
        SoftDependsOn: ["work-life-postgres", "work-life-scheduler", "agent-turns", "gc", "tabula", "gc-ping"],
        Description: "Calls an agent in at night when the same red alert repeats unanswered; the primary, else its cover.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        var options = new CallInOptions();
        configuration.GetSection(CallInOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CallInRegistry>();
        services.TryAddSingleton<IAvailabilityOverrides>(sp => sp.GetRequiredService<CallInRegistry>());

        services.AddSingleton<Bazaar.Server.Agents.Turns.Context.IContextSource>(sp => new CallInContextSource(sp.GetRequiredService<IAlertStore>()));
        services.TryAddSingleton<ICallInWorld>(sp => new CallInWorld(
            sp.GetRequiredService<IAlertStore>(),
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IAgentDirectoryReader>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetRequiredService<ILeaseStore>(),
            sp.GetRequiredService<IAgentAvailabilityReader>(),
            sp.GetRequiredService<CallInOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ICoverResolver>(),
            sp.GetService<Bazaar.Server.Gc.Write.IGcLogWriter>(),
            sp.GetService<Bazaar.Server.Setup.FirstRun.IGeneralGcReader>(),
            sp.GetService<Bazaar.Server.Security.Audit.IAuditLog>(),
            sp.GetService<Bazaar.Server.GcPing.IGcPinger>()));
        services.TryAddSingleton(sp => new CallInPass(sp.GetRequiredService<ICallInWorld>(), sp.GetRequiredService<CallInRegistry>(), sp.GetRequiredService<CallInOptions>(), sp.GetRequiredService<TimeProvider>()));
        services.AddHostedServiceOrIdle(
            "work-life-alert-callin", "pass",
            [typeof(IAlertStore), typeof(IAgentStore), typeof(IAgentDirectoryReader), typeof(IInboxStore), typeof(ILeaseStore), typeof(IAgentAvailabilityReader)],
            sp => new CallInService(sp.GetRequiredService<CallInPass>(), sp.GetRequiredService<CallInOptions>(), sp.GetRequiredService<ILogger<CallInService>>()));
    }
}

/// <summary>Runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class CallInService(CallInPass pass, CallInOptions options, ILogger<CallInService> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Red-alert call-in is on (every {Interval} s).")]
    private partial void LogOn(int interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Red-alert call-in pass: {CalledIn} called in, {Released} released, {Skipped} skipped.")]
    private partial void LogPass(int calledIn, int released, int skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Red-alert call-in pass failed; it runs again next interval.")]
    private partial void LogFailed(Exception ex);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogOn(options.PassIntervalSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.PassIntervalSeconds));
        do
        {
            try
            {
                var r = await pass.RunAsync(stoppingToken).ConfigureAwait(false);
                if (r.CalledIn + r.Released + r.Skipped > 0)
                {
                    LogPass(r.CalledIn, r.Released, r.Skipped);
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
