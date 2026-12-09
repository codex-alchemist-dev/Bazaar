using Bazaar.Server.Alerts;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Observatory;

/// <summary>
/// The Observatory module (doc 23): usage by agent, model and source, GC cost chips, lane near-limit state and the dashboard card.
/// The Postgres provider supplies <see cref="IUsageReader"/>, <see cref="ILaneReader"/> and the <c>usage_hour</c> store from the gateway's tables;
/// the cost calculator prices from the gateway <see cref="PriceTable"/> when one is registered (unknown otherwise). The rollup job
/// (<see cref="UsageRollupJobHandler"/>) runs through Module.Jobs and does nothing without a store.
/// Settings: <c>Bazaar:Observatory:NearLimitPercent</c>, <c>:LongPromptTokens</c>, <c>:EstimateLabel</c>.
/// </summary>
public sealed class ObservatoryComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "observatory",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["gateway-catalogue", "alerts", "jobs"],
        Provides: ["observatory:usage", "observatory:cost-chip", "observatory:lanes", "observatory:price-calculator", "observatory:usage-rollup"],
        Description: "Tracks model usage and cost by agent, model and source, and shows lane near-limit state on the usage dashboard.",
        Tags: ["observability", "ai-gateway"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        // The dashboard card and cost chip routes belong to this module (BAZAAR-COMPONENTS 3.2, PROPOSED): switched off, nothing maps and the paths answer 404.
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ObservatoryEndpoints>();
        services.AddSingleton(_ => ReadOptions(configuration));
        var staleDays = PriceStaleDays.Parse(configuration[PriceStaleDays.ConfigKey]);
        // The stale-days value is read for each basis from the live source (the catalogue registers one over the settings store); without it, the config value.
        services.TryAddSingleton<IUsageCostCalculator>(sp => PriceTableCostCalculator.FromSource(
            () => sp.GetService<PriceTable>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<IPriceStaleDaysSource>() ?? new FixedPriceStaleDays(staleDays)));
        services.AddSingleton<IObservatoryService>(sp => new ObservatoryService(
            sp.GetRequiredService<IUsageReader>(),
            sp.GetRequiredService<IUsageCostCalculator>(),
            sp.GetRequiredService<ILaneReader>(),
            sp.GetRequiredService<ObservatoryOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<IUsageHourReader>()));

        // The usage_hour rollup (doc 23). The store comes from the Postgres provider; the job is idempotent.
        services.AddSingleton<UsageRollupJobHandler>(sp => new UsageRollupJobHandler(
            sp.GetRequiredService<IUsageReader>(),
            sp.GetRequiredService<IUsageHourStore>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<UsageRollupJobHandler>());
        services.AddSingleton(new RecurringJob(UsageRollupJobHandler.JobKind, UsageRollupJobHandler.Interval));

        // The quota producer for the Alert module (doc 96 row 11): a scheduled sweep, never a read path. Without Alerts it does nothing.
        services.AddSingleton<QuotaAlertSweep>(sp => new QuotaAlertSweep(
            sp.GetRequiredService<IObservatoryService>(),
            sp.GetService<IAlertPublisher>(),
            sp.GetService<ILogger<QuotaAlertSweep>>()));
        services.AddSingleton<IJobHandler>(sp => new QuotaAlertJobHandler(sp.GetRequiredService<QuotaAlertSweep>()));
        services.AddSingleton(new RecurringJob(QuotaAlertJobHandler.JobKind, QuotaAlertSweep.Interval));
        services.AddHostedService<QuotaAlertFallbackService>();
    }

    public static ObservatoryOptions ReadOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection("Bazaar:Observatory");
        var defaults = new ObservatoryOptions();
        var percent = int.TryParse(section["NearLimitPercent"], out var p) ? p : defaults.NearLimitPercent;
        if (percent is < 1 or > 100)
        {
            throw new InvalidOperationException("Bazaar:Observatory:NearLimitPercent must be 1 to 100.");
        }

        return new ObservatoryOptions
        {
            NearLimitPercent = percent,
            LongPromptTokens = long.TryParse(section["LongPromptTokens"], out var l) && l >= 0 ? l : defaults.LongPromptTokens,
            EstimateLabel = !bool.TryParse(section["EstimateLabel"], out var e) || e,
        };
    }
}
