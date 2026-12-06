using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.HardwareProbe;

/// <summary>The hardware probe's contribution to the settings registry (doc 74 section 6.6).</summary>
public sealed class HardwareProbeSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => HardwareSettings.All;
}

/// <summary>
/// The hardware probe as a Bazaar Component (doc 74 sections 4 to 6). It merges what the provider modules report into one profile,
/// tiers it from a data table, stores it and diffs it on every re-probe. It never reads the OS itself: every read is a provider module.
/// Optional and off by default.
/// </summary>
public sealed class HardwareProbeComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:hardware-probe"],
        SoftDependsOn: ["kodo", "audit", "degradation"],
        EnabledByDefault: true,
        Description: "Detects CPU, memory, GPU, NPU, disks and virtualization through provider modules, merges the claims by confidence, assigns per-axis tiers and diffs profiles for drift.",
        Tags: ["hardware", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Readiness (doc 74 section 10): the tier table loaded and the store is wired. A profile that does not exist yet is "not wired", not broken.
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("tier-table", sp => sp.GetService<IHardwareTierSource>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("profile-store", sp => sp.GetService<IHardwareProfileStore>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            new ModuleProbe("profile", async (sp, ct) =>
            {
                var reader = sp.GetService<IHardwareProfileReader>();
                if (reader is null)
                {
                    return ProbeOutcome.NotWired;
                }

                return await reader.CurrentAsync(IHardwareProfileReader.ServerDeviceId, ct).ConfigureAwait(false) is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok;
            }));

        services.AddSingleton<ISettingContribution, HardwareProbeSettingContribution>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new HardwareProbeOptions());
        // No database, no profile history: the stand-in refuses a save and reads nothing, and health names the missing database until the
        // Postgres provider replaces it (owner, 2026-12-06). ProcessLocalHardwareProfileStore is a test fake only.
        services.TryAddSingleton<IHardwareProfileStore>(sp => new UnavailableHardwareProfileStore(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "profile-store", "Hardware Probe Postgres")));
        services.TryAddSingleton<IHardwareTierSource>(_ => new TableTierSource(TierTable.LoadShipped()));
        services.TryAddSingleton<HardwareProbeService>();
        services.TryAddSingleton<IHardwareProfileReader>(sp => sp.GetRequiredService<HardwareProbeService>());
        services.AddHostedService<HardwareProbeScheduler>();
    }
}
