using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ResourceLedger;

/// <summary>The resource ledger's contribution to the settings registry (doc 74 section 6.6).</summary>
public sealed class ResourceLedgerSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => LedgerSettings.All;
}

/// <summary>
/// The resource ledger as a Bazaar Component (doc 74 sections 6 to 8). It carries the engine, the live diagnostic, the capability
/// drift checks, the capacity planner and the background worker. It does not register a ledger: the in-memory engine forgets its leases
/// at a restart, which is the hazard doc 74 section 6.3 describes, so the durable (Postgres) ledger is the one a deployment registers
/// as <see cref="IResourceLedger"/> and <see cref="IResourceLedgerAdmin"/>. Optional and off by default.
/// </summary>
public sealed class ResourceLedgerComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "resource-ledger",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:resource-ledger"],
        SoftDependsOn: ["kodo", "audit"],
        EnabledByDefault: false,
        Description: "Leases scarce hardware (VRAM, RAM, VM processors, NPU sessions) from capacities the hardware probe measured, fails closed on unknown pools, and runs the live diagnostic and capability drift checks.",
        Tags: ["hardware", "infrastructure", "scheduling"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Readiness (doc 74 section 10). A pool or check that has not run is "not wired", never green: NotRun is not clean.
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("ledger", sp => sp.GetService<IResourceLedger>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("diagnostic", sp => sp.GetService<IDiagnosticSink>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("capability", sp =>
            {
                var service = sp.GetService<CapabilityService>();
                return service is null || service.Findings().Count == 0 || service.Unclean().Count > 0 ? ProbeOutcome.NotWired : ProbeOutcome.Ok;
            }));

        services.AddSingleton<ISettingContribution, ResourceLedgerSettingContribution>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<DiagnosticTuningSource>();
        services.TryAddSingleton<LiveDiagnostic>();
        services.TryAddSingleton<IDiagnosticSink>(sp => sp.GetRequiredService<LiveDiagnostic>());
        services.TryAddSingleton<IDiagnosticReader>(sp => sp.GetRequiredService<LiveDiagnostic>());
        services.TryAddSingleton<IDiagnosticBaselines>(sp => sp.GetRequiredService<LiveDiagnostic>());
        services.TryAddSingleton<ActualPathRegistry>();
        services.TryAddSingleton<IActualPathReporter>(sp => sp.GetRequiredService<ActualPathRegistry>());
        services.AddSingleton<ICapabilityCheck, DotnetVersionCheck>();
        services.AddSingleton<ICapabilityCheck, VirtualizationCheck>();
        services.AddSingleton<ICapabilityCheck, NpuDriverCheck>();
        services.AddSingleton<ICapabilityCheck>(sp => new ReportedPathCheck("local.execution_provider", "local-inference", "npu", sp.GetRequiredService<ActualPathRegistry>()));
        services.AddSingleton<ICapabilityCheck>(sp => new ReportedPathCheck("renderer.backend", "client", "vulkan", sp.GetRequiredService<ActualPathRegistry>()));
        services.AddSingleton<ICapabilityCheck>(sp => new ReportedPathCheck("runtime.api_path", "host", "native", sp.GetRequiredService<ActualPathRegistry>()));
        services.TryAddSingleton<CapabilityService>();
        services.AddHostedService<LedgerWorker>();
    }
}
