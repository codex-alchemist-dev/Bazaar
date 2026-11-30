using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.VmMounts.Containment;
using Bazaar.Server.VmMounts.Paths;
using Bazaar.Server.VmMounts.Profiles;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.VmMounts;

/// <summary>
/// Scoped VM mounts (docs/design/16-agent-vms-and-environments.md WP8) as a Bazaar Component. It owns no tables: <c>scoped_mount</c>
/// belongs to the <c>vms</c> component, so the manifest depends on it. The module's own table, <c>vm_mount_canary</c>, is migration
/// <c>Sql/components/vm_mounts/0001_canary.sql</c> (namespace <c>vm_mounts</c>), embedded in <c>Bazaar.Server.VmMounts.Postgres</c>.
/// </summary>
/// <remarks>
/// The host must also register: the stores (<c>AddBazaarVmMountsPostgres</c>, which needs the database connection), <c>IAuditLog</c>,
/// <see cref="IMountProvider"/> (the OS provider),
/// <see cref="IMountGuestChannel"/> (an adapter over the transport module) and <see cref="ICanarySink"/> (agent safety). Without
/// them the manager cannot be resolved, which is the safe failure. <see cref="IGuestScrubber"/> must be wired to the Vms lifecycle
/// (pause, then revert the disk); the default refuses, so a containment detach reports the failure. <see cref="IMountContentPolicy"/> defaults to
/// <see cref="DefaultMountContentPolicy"/> until the Identity mount allow-list is adapted to it.
/// </remarks>
public sealed class VmMountsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-mounts",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vms", "audit"],
        Provides: ["feature:vm-mounts"],
        Description: "Scoped mounts that give an agent VM access to chosen folders under the rules of the vms module.",
        Tags: ["vm", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarVmMounts(configuration);
    }
}

/// <summary>Registration helper for the scoped-mount module.</summary>
public static class VmMountsRegistration
{
    /// <summary>
    /// Registers the manager and its default parts. Settings come from the <c>VmMounts</c> section: <c>AgentsRoot</c> (required),
    /// <c>DenyPaths</c> (list) and <c>CaseInsensitive</c>. Everything else keeps the shipped defaults.
    /// </summary>
    public static IServiceCollection AddBazaarVmMounts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection("VmMounts");
        var root = section["AgentsRoot"];
        var deny = section.GetSection("DenyPaths").GetChildren().Select(c => c.Value).OfType<string>().ToArray();
        var caseInsensitive = bool.TryParse(section["CaseInsensitive"], out var ci) ? ci : OperatingSystem.IsWindows();
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("VmMounts:AgentsRoot is not configured; scoped mounts cannot start without it.");

        services.TryAddSingleton(new VmMountOptions { AgentsRoot = root, DenyPaths = deny, CaseInsensitive = caseInsensitive });
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IMountContentPolicy, DefaultMountContentPolicy>();
        services.TryAddSingleton<IGuestScrubber, RefusingGuestScrubber>();
        services.TryAddSingleton<IHardLinkProbe, NullHardLinkProbe>();
        services.TryAddSingleton<IMountAttachGuard, AllowAllMountAttachGuard>();
        services.TryAddSingleton<IGuestMountLayoutProvider>(sp => sp.GetRequiredService<VmMountOptions>());
        services.TryAddSingleton<IWorkShareLayout>(sp => sp.GetRequiredService<VmMountOptions>());
        services.TryAddSingleton<IProfileTransfer, GuestProfileTransfer>();
        services.TryAddSingleton<IMountManager, MountManager>();
        services.AddHostedService<MountWatchRearmService>();
        return services;
    }
}

/// <summary>Re-arms the canary watches of attached Soul mounts at startup, from the persisted canary records.</summary>
internal sealed class MountWatchRearmService(IMountManager manager) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken) =>
        await manager.RearmWatchesAsync(cancellationToken).ConfigureAwait(false);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
