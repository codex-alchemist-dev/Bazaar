using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// The pilot metrics module (doc 06 WP12; doc 10, Pilot metrics): a read-only rollup of vote flips, loop-guard trips per 100 threads,
/// tokens per outcome, fake-success rate and Skimmer miss rate, at <c>POST /company/pilot-metrics</c> for the owner.
/// The Council, Observatory and Skimmer sources are adapters over those modules' own ports; the guard, thread, outcome and fake-success
/// sources come from the Postgres provider. A metric with no source shows as unavailable with a reason.
/// Settings: <c>Bazaar:PilotMetrics:DefaultWindowDays</c> (14), <c>:MaxWindowDays</c> (90), <c>:MaxVotes</c> (2000).
/// </summary>
public sealed class PilotMetricsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "pilot-metrics",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["council", "observatory", "skimmer", "pilot-metrics-postgres"],
        Provides: ["pilot-metrics:report"],
        Description: "Shows the owner a read-only rollup of five pilot health measures over a time window, marking any it cannot measure.",
        Tags: ["observability", "pilot"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(_ => PilotMetricsOptions.Read(configuration));
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, PilotMetricsEndpoints>();

        // Adapters over other modules' ports. They resolve their dependency on each read, so a missing module reads as unavailable.
        services.TryAddSingleton<IVoteFlipSource>(sp => new CouncilVoteFlipSource(sp));
        services.TryAddSingleton<IUsageTokenSource>(sp => new UsageHourTokenSource(sp));
        services.TryAddSingleton<ISkimmerMissSource>(sp => new SkimmerLabelMissSource(sp));

        services.AddSingleton<IPilotMetricsService>(sp => new PilotMetricsService(
            sp.GetRequiredService<PilotMetricsOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IVoteFlipSource>(),
            sp.GetService<IGuardTripSource>(),
            sp.GetService<IThreadActivitySource>(),
            sp.GetService<IUsageTokenSource>(),
            sp.GetService<IOutcomeSource>(),
            sp.GetService<IFakeSuccessSource>(),
            sp.GetService<ISkimmerMissSource>()));
    }
}
