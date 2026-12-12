using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;
using Bazaar.Server.Vms.Provisioning;
using Bazaar.Server.Vms.Retirement;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Vms;

/// <summary>
/// The VMs component (doc 16). It registers the stores over the environment repository, the operation locks, the read port for other modules, the
/// one-time backend backfill, the <c>vm.*</c> settings keys and the agent VM-pair provisioner, and the VM backend router with the lifecycle service
/// and control port. The backends are not selected here: each backend component registers itself under its key, and the router resolves them
/// when it is first used, so the order of the components does not matter. With no backend the router, the lifecycle service and the control port
/// resolve to null and the agent pauser stays fail closed. The repository comes from <c>vms-postgres</c>. All registrations are TryAdd.
/// </summary>
public sealed class VmsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // The router builds the lifecycle service over the start guards and observers other modules contribute (egress, guest nonce) and the
        // containment check agent safety supplies; each is optional.
        SoftDependsOn: ["agent-safety", "vm-egress", "vm-guest-nonce", "vms-postgres"],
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

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IEnvironmentVmStore>(sp => new EnvironmentVmStore(sp.GetRequiredService<IEnvironmentRepository>()));
        services.TryAddSingleton(new VmOperationLocks());
        // The read port for other modules: it reads records and calls no backend.
        services.TryAddSingleton<IAgentVmDirectory>(sp => new EnvironmentAgentVmDirectory(sp.GetRequiredService<IEnvironmentRepository>(), sp.GetService<IVmBackend>()));

        // Rows written before the router have no backend key. The old host ran the first configured backend in the order Hyper-V, KVM,
        // Windows Sandbox, so that one takes the NULL rows once, at start. With no backend configured it logs and leaves them NULL.
        services.TryAddSingleton(sp => new VmBackendBackfill(sp.GetRequiredService<IEnvironmentRepository>()));
        services.AddHostedService(sp => new VmBackendBackfillService(
            sp.GetRequiredService<VmBackendBackfill>(),
            VmBackendComposition.LegacyKeyFrom(sp),
            sp.GetRequiredService<ILogger<VmBackendBackfillService>>()));
        services.AddBazaarVmBackendRouter(configuration);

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
        // Rows for a guest with no VM backend (doc 16 "Rows for the process guest", PROPOSED). Resolved only by the process guest provider.
        services.TryAddSingleton<IGuestVmRegistrar>(sp => new GuestVmRegistrar(
            sp.GetRequiredService<IEnvironmentRepository>(),
            sp.GetRequiredService<IGoldenImageWriter>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        // The sandbox VM port (doc 16 "Sandbox VM port", PROPOSED): no secrets, no mounts, egress denied by default.
        services.TryAddSingleton<ISandboxVmProvisioner>(sp => sp.GetService<VmLifecycleService>() is { } lifecycle
            ? new SandboxVmProvisioningService(
                sp.GetRequiredService<IEnvironmentRepository>(),
                sp.GetRequiredService<IEnvironmentRepository>(),
                lifecycle,
                sp.GetRequiredService<IVmProvisioningSettings>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : new NoBackendSandboxProvisioner());
        // Without a backend there is no lifecycle service, so retirement VM steps fail with a reason instead of the host failing to start.
        services.TryAddSingleton<IVmDiskRetirer>(sp => sp.GetService<VmLifecycleService>() is { } lifecycle
            ? new VmDiskRetirer(lifecycle, sp.GetService<IVmBackend>(), sp.GetService<IGoldenImageLookup>())
            : new NoBackendVmDiskRetirer());
        // The agent's VMs for retirement (doc 07 "Retirement"): both VMs, with the facts the parent-delete gate needs.
        services.TryAddSingleton<IRetirementVmSource>(sp => new VmRetirementSource(sp.GetRequiredService<IEnvironmentRepository>()));
    }
}
