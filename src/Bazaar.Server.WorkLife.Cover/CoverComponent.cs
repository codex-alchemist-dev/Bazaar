using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.TeamChat;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.WorkLife.Cover;

/// <summary>
/// Hands a mention for an agent that cannot answer to its cover, in the open (docs/design/09, "Cover takes mentions in the open"
/// [PROPOSED]). It holds no tables and no tools, and does nothing until <c>Bazaar:WorkLife:CoverMentions:Enabled</c> is true.
/// </summary>
public sealed class CoverComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-cover",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["work-life-scheduler"],
        Provides: ["feature:work-life-cover"],
        SoftDependsOn: ["agent-turns", "gc", "team-chat"],
        Description: "Pings the cover in the GC when an agent that is retired, on vacation or over its token quota is mentioned.",
        Tags: ["work-life", "agents"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new CoverOptions();
        configuration.GetSection(CoverOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton<ICoverWorld>(sp => new CoverWorld(
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetRequiredService<IGcPinger>(),
            sp.GetRequiredService<ICoverResolver>(),
            sp.GetRequiredService<CoverOptions>(),
            sp.GetService<IAgentAvailabilityReader>(),
            sp.GetServices<IAsyncAgentWakeGate>()));
        services.TryAddSingleton(sp => new CoverPass(sp.GetRequiredService<ICoverWorld>(), sp.GetRequiredService<CoverOptions>(), TimeProvider.System));
        services.AddHostedServiceOrIdle(
            "work-life-cover", "pass",
            [typeof(IAgentStore), typeof(IInboxStore), typeof(IGcPinger), typeof(ICoverResolver)],
            sp => new CoverService(sp.GetRequiredService<CoverPass>(), sp.GetRequiredService<CoverOptions>(), sp.GetRequiredService<ILogger<CoverService>>()));
    }
}

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class CoverService(CoverPass pass, CoverOptions options, ILogger<CoverService> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Cover for mentions is on (every {Interval}).")]
    private partial void LogOn(TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Cover pass: {HandedOn} mention(s) handed to a cover, {Notices} notice(s), {Waiting} waiting.")]
    private partial void LogPass(int handedOn, int notices, int waiting);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cover pass failed; it runs again next interval.")]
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
                if (r.HandedOn + r.Notices > 0)
                {
                    LogPass(r.HandedOn, r.Notices, r.Waiting);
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
