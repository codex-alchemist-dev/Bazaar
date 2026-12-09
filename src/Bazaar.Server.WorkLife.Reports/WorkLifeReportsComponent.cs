using Bazaar.Server.Modules.Health;
using Bazaar.Server.Observatory;
using Bazaar.Server.OutcomeLedger.Abstractions;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>
/// The usage-to-cost report and shift A/B harness (docs/design/09, WP11, "Measuring whether shifts save money"). Analysis only: it reads
/// shift windows from the schedule source and hourly usage from the Observatory rollup, writes nothing, and answers
/// <c>POST /company/work-life/shift-cost</c>. Cost per accepted item needs an <see cref="IAcceptedItemSource"/> and the guardrails an
/// <see cref="IGuardrailSource"/>. When another module registers one it is used; otherwise, if an <see cref="IOutcomeLedgerReader"/> is
/// resolvable (outcome ledger with a database), ledger-backed adapters supply them (doc 11, "Read side and consumers"). With neither,
/// those figures are reported as unavailable with the reason and the ports stay unregistered.
/// Settings: <c>Bazaar:WorkLifeReports:DefaultWindowDays</c>, <c>:MaxWindowDays</c>, <c>:GuardrailTolerancePct</c>; the bar is <c>schedule.shift_cost_bar_pct</c>.
/// </summary>
public sealed class WorkLifeReportsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "work-life-reports",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["observatory", "work-life-scheduler", "work-life-postgres", "outcome-ledger"],
        Provides: ["work-life:shift-cost-report"],
        Description: "Reports agent usage cost per shift and compares two shift setups against the cost bar.",
        Tags: ["work-life", "observability"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(ShiftCostReportOptions.Read(configuration));
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ShiftCostEndpoints>();
        // Without the usage_hour reader (Observatory off or no database) the service is absent and the route answers 503.
        services.AddSingleton(sp => sp.GetService<IUsageHourReader>() is { } usage
            ? new ShiftCostReportService(
                usage,
                sp.GetService<IUsageCostCalculator>(),
                sp.GetService<IAgentScheduleSource>(),
                sp.GetService<IAcceptedItemSource>() ?? (sp.GetService<IOutcomeLedgerReader>() is { } r1 ? new OutcomeLedgerAcceptedItemSource(r1) : null),
                sp.GetService<IGuardrailSource>() ?? (sp.GetService<IOutcomeLedgerReader>() is { } r2 ? new OutcomeLedgerGuardrailSource(r2) : null),
                sp.GetService<ISettingStore>(),
                sp.GetRequiredService<ShiftCostReportOptions>())
            : null!);
    }
}
