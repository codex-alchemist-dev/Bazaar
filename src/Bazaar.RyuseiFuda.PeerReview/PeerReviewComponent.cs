using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.GcPing;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.WorkLife;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.RyuseiFuda.PeerReview;

/// <summary>
/// Asks a reviewer agent, in the card's GC, to review each card that reaches Review (docs/design/12, "Peer review of cards in Review"
/// [PROPOSED]). It holds no tables and no tools, and does nothing until <c>Bazaar:PeerReview:Enabled</c> is true.
/// </summary>
public sealed class PeerReviewComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "ryusei-peer-review",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["kanban"],
        Provides: ["feature:ryusei-peer-review"],
        SoftDependsOn: ["agent-turns", "gc", "gc-ping"],
        Description: "Pings a reviewer agent in the card's GC when a card reaches Review; the reviewer answers there and moves the card.",
        Tags: ["company"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = new PeerReviewOptions();
        configuration.GetSection(PeerReviewOptions.SectionName).Bind(options);
        options.Validate();
        services.TryAddSingleton(options);
        if (!options.Enabled)
        {
            return;
        }

        services.TryAddSingleton<IPeerReviewWorld>(sp => new PeerReviewWorld(
            sp.GetRequiredService<TaskService>(),
            sp.GetRequiredService<IGcPinger>(),
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetService<IAgentAvailabilityReader>(),
            sp.GetRequiredService<PeerReviewOptions>().MaxCardsPerPass));
        services.TryAddSingleton(sp => new PeerReviewPass(sp.GetRequiredService<IPeerReviewWorld>(), sp.GetRequiredService<PeerReviewOptions>()));
        services.AddHostedServiceOrIdle(
            "ryusei-peer-review", "pass",
            [typeof(TaskService), typeof(IBoardDirectoryReader), typeof(IGcPinger), typeof(IAgentStore), typeof(IInboxStore)],
            sp => new PeerReviewService(sp.GetRequiredService<PeerReviewPass>(), sp.GetRequiredService<PeerReviewOptions>(), sp.GetRequiredService<ILogger<PeerReviewService>>()));
    }
}

/// <summary>The loop that runs the pass on its interval. A failed pass is logged and the loop carries on.</summary>
public sealed partial class PeerReviewService(PeerReviewPass pass, PeerReviewOptions options, ILogger<PeerReviewService> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Peer review of cards in Review is on (every {Interval}).")]
    private partial void LogOn(TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Peer review pass: {Requested} request(s) posted, {Without} card(s) with no reviewer.")]
    private partial void LogPass(int requested, int without);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Peer review pass failed; it runs again next interval.")]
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
                if (r.Requested + r.ReAsked + r.Reassigned > 0)
                {
                    LogPass(r.Requested, r.WithoutReviewer);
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
