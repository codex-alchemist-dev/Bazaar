using Bazaar.Server.ModuleHost;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.HostServices;

/// <summary>
/// The guarded host services as a Bazaar Component (doc 48 section 1.1). It registers <see cref="IModuleHostServicesFactory"/> as
/// <see cref="GuardedModuleHostServicesFactory"/> over <see cref="BackedModuleHostServicesFactory"/>: data goes to the
/// registered <see cref="IModuleDataSource"/>s, and each other service is the one the host registered, or a service that refuses
/// every call as unavailable (fail closed, doc 48 section 1.1 PROPOSED).
/// </summary>
public sealed class ModuleHostServicesComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-host-services",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["module-permissions"],
        Provides: ["feature:module-permissions-host-services"],
        Description: "Guarded data, GC post, pane, job and device services for hosted modules.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IModuleHostServicesFactory>(sp => new GuardedModuleHostServicesFactory(
            new BackedModuleHostServicesFactory(sp),
            sp.GetRequiredService<IModulePermissionGate>()));
    }
}

/// <summary>Thrown by a host service the host has not registered. It is a refusal, not a stub: nothing is done and nothing is faked.</summary>
public sealed class ModuleHostServiceUnavailableException(string service)
    : InvalidOperationException($"The host offers no {service} service to modules yet.");

/// <summary>The unguarded services behind the guard: the registered ones, with fail-closed stand-ins for the missing ones.</summary>
internal sealed class BackedModuleHostServicesFactory(IServiceProvider services) : IModuleHostServicesFactory
{
    public IModuleHostServices CreateFor(string moduleId) => new Backed(
        moduleId,
        new ModuleDataRouter(services.GetServices<IModuleDataSource>()),
        services.GetService<IModuleGcPoster>() ?? new UnavailableGc(),
        services.GetService<IModulePaneRegistry>() ?? new UnavailablePanes(),
        services.GetService<IModuleJobScheduler>() ?? new UnavailableJobs(),
        services.GetService<IModuleDeviceAccess>() ?? new UnavailableDevices());

    private sealed record Backed(string ModuleId, IModuleData Data, IModuleGcPoster Gc, IModulePaneRegistry Panes, IModuleJobScheduler Jobs, IModuleDeviceAccess Devices) : IModuleHostServices;

    private sealed class UnavailableGc : IModuleGcPoster
    {
        public ValueTask<ModuleGcPostResult> PostAsync(ModuleGcPost post, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("GC post");
    }

    private sealed class UnavailablePanes : IModulePaneRegistry
    {
        public ValueTask RegisterAsync(ModulePaneDeclaration pane, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("pane");

        public ValueTask UnregisterAsync(string paneId, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("pane");
    }

    private sealed class UnavailableJobs : IModuleJobScheduler
    {
        public ValueTask<ModuleJobTicket> ScheduleAsync(ModuleJobRequest request, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("job");

        public ValueTask<bool> CancelAsync(ModuleJobTicket ticket, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("job");
    }

    private sealed class UnavailableDevices : IModuleDeviceAccess
    {
        public ValueTask<ModuleDeviceResult> InvokeAsync(ModuleDeviceCall request, CancellationToken ct = default) => throw new ModuleHostServiceUnavailableException("device");
    }
}
