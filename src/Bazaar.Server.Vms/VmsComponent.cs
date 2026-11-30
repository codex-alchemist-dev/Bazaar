using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Provisioning;
using Bazaar.Server.Vms.Retirement;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms;

/// <summary>
/// The manifest for Bazaar.Server.Vms (baseline-zero B1). Carries the component identity so the host can compose it and the section F manifest
/// ratchet passes. The existing <c>AddBazaar*</c> calls in the host still register the stores, locks and backends. This component adds the
/// <c>vm.*</c> settings keys and the agent VM-pair provisioner (doc 16); all registrations are TryAdd, so nothing is registered twice.
/// </summary>
public sealed class VmsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:vms"],
        Description: "Agent VM feature: the lifecycle service that starts and retires agents' virtual machines, including their disks.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<IVmProvisioningSettings>("provisioning-settings"),
            ModuleProbe.Resolves<IAgentEnvironmentProvisioner>("environment-provisioner"),
            ModuleProbe.Resolves<IVmDiskRetirer>("disk-retirer"));
        ArgumentNullException.ThrowIfNull(configuration);

        // The vm.* settings keys, contributed to the registry the host composes.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, VmSettingContribution>());

        // Provisioning reads the live settings when a settings store exists, and the doc 16 defaults otherwise.
        services.TryAddSingleton<IVmProvisioningSettings>(sp => sp.GetService<ISettingStore>() is { } store
            ? new StoreVmProvisioningSettings(store)
            : new DefaultVmProvisioningSettings());

        // The pair provisioner needs the lifecycle service, which exists only when a VM backend is configured.
        services.TryAddSingleton<IAgentEnvironmentProvisioner>(sp => sp.GetService<VmLifecycleService>() is { } lifecycle
            ? new AgentEnvironmentProvisioningService(
                sp.GetRequiredService<IEnvironmentRepository>(),
                sp.GetRequiredService<IEnvironmentRepository>(),
                lifecycle,
                sp.GetRequiredService<IVmProvisioningSettings>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : new NoBackendEnvironmentProvisioner());
        // Without a backend there is no lifecycle service, so retirement VM steps fail with a reason instead of the host failing to start.
        services.TryAddSingleton<IVmDiskRetirer>(sp => sp.GetService<VmLifecycleService>() is { } lifecycle
            ? new VmDiskRetirer(lifecycle, sp.GetService<IVmBackend>(), sp.GetService<IGoldenImageLookup>())
            : new NoBackendVmDiskRetirer());
        // The agent's VMs for retirement (doc 07 "Retirement"): both VMs, with the facts the parent-delete gate needs.
        services.TryAddSingleton<IRetirementVmSource>(sp => new VmRetirementSource(sp.GetRequiredService<IEnvironmentRepository>()));
    }
}
