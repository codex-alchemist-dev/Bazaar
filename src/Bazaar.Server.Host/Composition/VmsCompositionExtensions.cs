using Bazaar.Server.AgentSafety.Containment;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.HyperV;
using Bazaar.Server.Vms.HyperV.PowerShell;
using Bazaar.Server.Vms.Kvm;
using Bazaar.Server.Vms.Kvm.Virsh;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Ports;
using Bazaar.Server.Vms.WindowsSandbox;
using Bazaar.Server.Vms.WindowsSandbox.WsbCli;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using HyperVParentResolver = Bazaar.Server.Vms.HyperV.DirectoryParentResolver;
using KvmParentResolver = Bazaar.Server.Vms.Kvm.DirectoryParentResolver;
using ModuleAgentVmDirectory = Bazaar.Server.Vms.Abstractions.IAgentVmDirectory;
using ModuleVmControl = Bazaar.Server.Vms.Abstractions.IVmControl;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The Vms module in the host: the environment repository and store, the operation locks, and the lifecycle service. The lifecycle
/// service needs a backend, so it is registered only when one is configured. Without a backend, the agent pauser stays fail closed.
/// The cross-module ports (<c>Bazaar.Server.Vms.Abstractions</c>) follow the same rule: the directory only reads records and is always
/// registered; the control port needs the lifecycle service, so it exists only with a backend.
/// </summary>
public static class VmsCompositionExtensions
{
    /// <summary>Configuration section for the Hyper-V backend. Keys: ImageDirectory (golden image VHDX files), VmDirectory (child disks), ScriptDirectory.</summary>
    public const string HyperVSection = "Bazaar:Vms:HyperV";

    /// <summary>Configuration section for the KVM backend. Keys: ImageDirectory (golden image qcow2 files), VmDirectory (child disks), ConnectionUri (default qemu:///system).</summary>
    public const string KvmSection = "Bazaar:Vms:Kvm";

    /// <summary>Configuration section for the Windows Sandbox backend. Keys: HostBaseImage (GUID), ConfigDirectory, Networking.</summary>
    public const string WindowsSandboxSection = "Bazaar:Vms:WindowsSandbox";

    /// <summary>The operator's default backend key for a new VM (<c>hyperv</c>, <c>kvm</c> or <c>windows-sandbox</c>). Unset means creation fails closed.</summary>
    public const string DefaultBackendKey = "Bazaar:Vms:DefaultBackend";

    /// <summary>Registers the Vms module. Expects the shared <c>NpgsqlDataSource</c> to be registered already.</summary>
    public static IServiceCollection AddBazaarVms(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new EnvironmentRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IEnvironmentVmStore>(sp => new EnvironmentVmStore(sp.GetRequiredService<EnvironmentRepository>()));
        services.TryAddSingleton<IAgentVmDirectory>(sp => new RepositoryAgentVmDirectory(sp.GetRequiredService<EnvironmentRepository>()));
        services.TryAddSingleton(new VmOperationLocks());
        // The read port for other modules (not the agent pauser's directory above): it reads records and calls no backend.
        services.TryAddSingleton<ModuleAgentVmDirectory>(sp => new EnvironmentAgentVmDirectory(sp.GetRequiredService<EnvironmentRepository>(), sp.GetService<IVmBackend>()));

        // Every backend whose section is set registers; none is chosen by order (DECIDED, "Providers are just modules on Core"). The router
        // is the one IVmBackend the consumers see, and it routes each call by backend key (doc 16, "VM backend router").
        // Each backend's host facts fail closed on the wrong OS, so a backend that cannot run here is still configured but refuses its calls.
        var backends = new Dictionary<string, IVmBackend>(StringComparer.Ordinal);
        if (HyperVFromConfiguration(configuration) is { } hyperV)
        {
            backends[VmBackendKeys.HyperV] = hyperV;
        }

        if (KvmFromConfiguration(configuration) is { } kvm)
        {
            backends[VmBackendKeys.Kvm] = kvm;
        }

        if (WindowsSandboxFromConfiguration(configuration) is { } sandbox)
        {
            backends[VmBackendKeys.WindowsSandbox] = sandbox;
        }

        if (backends.Count > 0)
        {
            var defaultBackend = configuration[DefaultBackendKey];
            var options = new VmBackendRouterOptions(string.IsNullOrWhiteSpace(defaultBackend) ? null : defaultBackend);
            IVmBackend router = new VmBackendRouter(backends, options);
            services.TryAddSingleton(router);
            services.TryAddSingleton(sp => new VmLifecycleService(
                sp.GetRequiredService<IEnvironmentVmStore>(),
                sp.GetRequiredService<IVmBackend>(),
                sp.GetRequiredService<VmOperationLocks>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetService<IAgentContainmentCheck>()));
            services.TryAddSingleton<ModuleVmControl>(sp => new LifecycleVmControl(sp.GetRequiredService<VmLifecycleService>()));
        }

        // Rows written before the router have no backend key. The old Host ran the first configured backend in the order Hyper-V, KVM,
        // Windows Sandbox, so that one takes the NULL rows once, at start. With no backend configured it logs and leaves them NULL.
        var legacyBackendKey = VmBackendBackfill.LegacyBackendKey(backends.Keys);
        services.TryAddSingleton(sp => new VmBackendBackfill(sp.GetRequiredService<EnvironmentRepository>()));
        services.AddHostedService(sp => new VmBackendBackfillService(
            sp.GetRequiredService<VmBackendBackfill>(),
            legacyBackendKey,
            sp.GetRequiredService<ILogger<VmBackendBackfillService>>()));

        return services;
    }

    /// <summary>The Hyper-V backend, or null when its section does not name all three directories.</summary>
    private static HyperVBackend? HyperVFromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(HyperVSection);
        var imageDirectory = section["ImageDirectory"];
        var vmDirectory = section["VmDirectory"];
        var scriptDirectory = section["ScriptDirectory"];
        if (string.IsNullOrWhiteSpace(imageDirectory) || string.IsNullOrWhiteSpace(vmDirectory) || string.IsNullOrWhiteSpace(scriptDirectory))
        {
            return null;
        }

        return new HyperVBackend(
            new PowerShellHyperVHost(new ProcessHyperVCommandRunner(), scriptDirectory, vmDirectory),
            new Bazaar.Server.Vms.HyperV.DirectoryParentResolver(imageDirectory),
            new HyperVHostFacts());
    }

    /// <summary>The KVM backend, or null when its section does not name an image directory and a VM directory.</summary>
    private static KvmBackend? KvmFromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(KvmSection);
        var imageDirectory = section["ImageDirectory"];
        var vmDirectory = section["VmDirectory"];
        if (string.IsNullOrWhiteSpace(imageDirectory) || string.IsNullOrWhiteSpace(vmDirectory))
        {
            return null;
        }

        var connectionUri = section["ConnectionUri"];
        var options = string.IsNullOrWhiteSpace(connectionUri)
            ? new VirshKvmOptions(vmDirectory)
            : new VirshKvmOptions(vmDirectory, connectionUri);
        return new KvmBackend(
            new VirshKvmHost(new ProcessKvmCommandRunner(), options),
            new KvmParentResolver(imageDirectory),
            new KvmHostFacts());
    }

    /// <summary>The Windows Sandbox backend, or null when its section does not name a base image and a config directory.</summary>
    private static WindowsSandboxBackend? WindowsSandboxFromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(WindowsSandboxSection);
        var configDirectory = section["ConfigDirectory"];
        if (!Guid.TryParse(section["HostBaseImage"], out var baseImage) || string.IsNullOrWhiteSpace(configDirectory))
        {
            return null;
        }

        var networking = Enum.TryParse<WindowsSandboxNetworking>(section["Networking"], ignoreCase: true, out var parsed)
            ? parsed
            : WindowsSandboxNetworking.Disable;
        return new WindowsSandboxBackend(
            new WsbCliSandboxHost(new ProcessWsbCommandRunner(), configDirectory),
            new WindowsSandboxHostFacts(),
            new WindowsSandboxOptions(baseImage, networking));
    }
}
