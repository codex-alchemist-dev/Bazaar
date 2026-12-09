using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmMounts.Recovery;

/// <summary>
/// Unmount on VM stop and crash recovery, plus leaked-mount health, for scoped VM mounts (docs/design/16-agent-vms-and-environments.md,
/// "Mount recovery and leaked-mount health"; PROPOSED). It only calls <see cref="IMountManager"/> and reads the mount store and the VM
/// directory. When one of them is not registered it composes nothing and the probe says so (not wired), never failing the host.
/// </summary>
public sealed class VmMountsRecoveryComponent : ICdaxModule
{
    private const string _manifestId = "vm-mounts-recovery";

    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: _manifestId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["vm-mounts", "vm-mounts-postgres", "vms", "audit"],
        Provides: ["vm-mounts:recovery"],
        Description: "Detaches scoped VM mounts left over when a VM stops or the host crashes, and reports leaked mounts to health.",
        Tags: ["vm", "storage", "safety"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, new ModuleProbe("vm-mounts.leaked", LeakProbeAsync));
        services.TryAddSingleton(MountRecoveryOptions.From(configuration));
        services.TryAddSingleton(TimeProvider.System);
        Type[] needs = [typeof(IScopedMountStore), typeof(IAgentVmDirectory), typeof(IMountManager), typeof(IAuditLog)];
        services.TryAddSingletonOrNull<MountRecoveryPass>(
            _manifestId,
            "pass",
            needs,
            sp => ActivatorUtilities.CreateInstance<MountRecoveryPass>(sp));
        services.AddHostedServiceOrIdle(
            _manifestId,
            "service",
            needs,
            sp => new MountRecoveryService(
                sp.GetRequiredService<MountRecoveryPass>(),
                sp.GetRequiredService<MountRecoveryOptions>(),
                sp.GetRequiredService<TimeProvider>()));
    }

    private static ValueTask<ProbeOutcome> LeakProbeAsync(IServiceProvider sp, CancellationToken ct)
    {
        var pass = sp.GetService<MountRecoveryPass>();
        if (pass is null)
        {
            return ValueTask.FromResult(ProbeOutcome.NotWired);
        }

        var last = pass.Last;
        if (last is null)
        {
            return ValueTask.FromResult(ProbeOutcome.Ok);
        }

        return ValueTask.FromResult(last.Succeeded && last.Leaked.Count == 0 ? ProbeOutcome.Ok : ProbeOutcome.Broken);
    }
}
