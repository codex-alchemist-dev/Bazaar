using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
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
/// The component registers nothing until <c>VmMounts:AgentsRoot</c> is set, so a host with no mount root has no mount manager (agent safety's
/// containment then reports the mount leg as not composed). The manager is built only when its ports are registered: the stores
/// (<c>vm-mounts-postgres</c>), <c>IAuditLog</c>, <see cref="IMountProvider"/> and <see cref="IMountGuestChannel"/> and <see cref="ICanarySink"/>
/// (<c>vm-mounts-providers</c>, which replaces agent safety's canary sink when it is composed). Without them <seecref="IMountManager"/> resolves to
/// null, never to a partly built manager. <see cref="IGuestScrubber"/> must be wired to the Vms lifecycle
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
        // The mount ports come from the providers adapter and the stores from the Postgres provider; without them the manager is not built.
        SoftDependsOn: ["vm-mounts-providers", "vm-mounts-postgres", "degradation"],
        Provides: ["feature:vm-mounts"],
        Description: "Scoped mounts that give an agent VM access to chosen folders under the rules of the vms module.",
        Tags: ["vm", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (VmMountsRegistration.IsConfigured(configuration))
        {
            services.AddBazaarVmMounts(configuration);
        }
    }
}

/// <summary>Registration helper for the scoped-mount module.</summary>
public static class VmMountsRegistration
{
    /// <summary>True when <c>VmMounts:AgentsRoot</c> is set, which is what makes the module wanted.</summary>
    public static bool IsConfigured(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return !string.IsNullOrWhiteSpace(configuration.GetSection(SectionName)["AgentsRoot"]);
    }

    /// <summary>The configuration section of the mount module.</summary>
    public const string SectionName = "VmMounts";

    private const string _manifestId = "vm-mounts";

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
        // Fail closed: with no OS probe module composed (vm-mounts-linux, vm-mounts-windows) every tree that holds a file is refused, and health says why.
        services.TryAddSingleton<IHardLinkProbe>(sp =>
        {
            DegradedPart part = new(_manifestId, "hard-link-probe", ["an OS hard-link probe provider (vm-mounts-linux or vm-mounts-windows)"]);
            sp.GetService<IDegradedParts>()?.Report(part.Module, part.Part, part.Missing);
            return new UnavailableHardLinkProbe(part);
        });
        services.TryAddSingleton<IMountAttachGuard, AllowAllMountAttachGuard>();
        services.TryAddSingleton<IGuestMountLayoutProvider>(sp => sp.GetRequiredService<VmMountOptions>());
        services.TryAddSingleton<IWorkShareLayout>(sp => sp.GetRequiredService<VmMountOptions>());
        services.TryAddSingleton<IProfileTransfer, GuestProfileTransfer>();
        // Built only when the ports other modules supply are registered; null (never a partly built manager) otherwise. Order-free: checked at resolve time.
        Type[] managerNeeds = [typeof(IScopedMountStore), typeof(ICanaryStore), typeof(IMountProvider), typeof(IMountGuestChannel), typeof(ICanarySink), typeof(IAuditLog)];
        services.TryAddSingletonOrNull<IMountManager>(
            "vm-mounts",
            "manager",
            managerNeeds,
            sp => ActivatorUtilities.CreateInstance<MountManager>(sp));
        services.AddHostedServiceOrIdle(
            "vm-mounts",
            "watch-rearm",
            managerNeeds,
            sp => new MountWatchRearmService(sp.GetRequiredService<IMountManager>()));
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
