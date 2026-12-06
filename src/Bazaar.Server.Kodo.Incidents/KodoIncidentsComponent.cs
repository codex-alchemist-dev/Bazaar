using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Incidents;
using Cdax.Kodo.Responder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Kodo.Incidents;

/// <summary>
/// Kodo incident mode (doc 46 section 16.3) as an optional module: the <see cref="IncidentController"/> over a store, a journal, the
/// owner approval gate and the freeze listeners other modules register. Without it the Kodo incident-exit control answers
/// <c>no_incident_support</c> and nothing else changes.
/// </summary>
public sealed class KodoIncidentsComponent : ICdaxModule
{
    /// <summary>Configuration section: <c>Bazaar:Kodo:Incidents</c>.</summary>
    public const string SectionName = "Bazaar:Kodo:Incidents";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "kodo-incidents",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["kodo", "kodo-incidents-postgres", "security"],
        Provides: ["feature:kodo-incidents"],
        Description: "Kodo incident mode: durable incident records, the freeze fan-out and the owner-approved exit.",
        Tags: ["observability"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IIncidentStore>("incident-store"),
            ModuleProbe.Resolves<IApprovalGate>("approval-gate"),
            ModuleProbe.Resolves<IncidentController>("controller"));
        services.TryAddSingleton(ReadOptions(configuration.GetSection(SectionName)));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIncidentFreezeSink>(sp => new FanOutFreezeSink(
            sp.GetServices<Bazaar.Server.Kodo.Incidents.IKodoFreezeListener>(),
            sp.GetRequiredService<ILogger<FanOutFreezeSink>>()));
        services.AddHostedService<IncidentRecoveryService>();
        // The controller needs a store, a journal and the approval gate. When any is absent it resolves to null (never throws), so the exit
        // control answers no_incident_support and health names what is missing.
        services.AddDegradationNeed(Manifest.Id, "controller", typeof(IIncidentStore), typeof(IIncidentJournal), typeof(IApprovalGate));
        services.TryAddSingleton<IncidentController>(sp => BuildController(sp)!);
    }

    /// <summary>Builds the controller, or returns null (reported as degraded) when the store, journal or approval gate is not available.</summary>
    internal static IncidentController? BuildController(IServiceProvider sp)
    {
        IIncidentStore? store = sp.GetOptional<IIncidentStore>("kodo-incidents", "controller");
        IIncidentJournal? journal = sp.GetOptional<IIncidentJournal>("kodo-incidents", "controller");
        IApprovalGate? gate = sp.GetOptional<IApprovalGate>("kodo-incidents", "controller");
        if (store is null || journal is null || gate is null)
        {
            return null;
        }

        return new IncidentController(
            store,
            journal,
            sp.GetRequiredService<IIncidentFreezeSink>(),
            gate,
            sp.GetRequiredService<IncidentOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            notifier: sp.GetService<IncidentNotifier>());
    }

    /// <summary>Reads <c>CriticalRedGraceSeconds</c>, <c>StabilityWindowSeconds</c>, <c>EnterRequiresStepUp</c>, <c>JournalLookBackSeconds</c> and <c>ConfigAllowlist</c> (comma list). A bad value throws at start.</summary>
    internal static IncidentOptions ReadOptions(IConfigurationSection? section)
    {
        IncidentOptions options = new();
        if (section is null)
        {
            return options;
        }

        if (int.TryParse(section["CriticalRedGraceSeconds"], out int grace))
        {
            options = options with { CriticalRedGrace = TimeSpan.FromSeconds(grace) };
        }

        if (int.TryParse(section["StabilityWindowSeconds"], out int stable))
        {
            options = options with { StabilityWindow = TimeSpan.FromSeconds(stable) };
        }

        if (int.TryParse(section["JournalLookBackSeconds"], out int look))
        {
            options = options with { JournalLookBack = TimeSpan.FromSeconds(look) };
        }

        if (bool.TryParse(section["EnterRequiresStepUp"], out bool step))
        {
            options = options with { EnterRequiresStepUp = step };
        }

        if (section["ConfigAllowlist"] is { Length: > 0 } list)
        {
            options = options with
            {
                ConfigAllowlist = new HashSet<string>(list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal),
            };
        }

        options.Validate();
        return options;
    }
}
