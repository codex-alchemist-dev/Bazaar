using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmEnvironment.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// Environment convergence as a Bazaar Component (docs/design/16 "Environment convergence", PROPOSED). It wraps the VM module's
/// <see cref="IAgentEnvironmentProvisioner"/> so a hire also starts the new VMs and mounts the agent's work share into them. It needs a VM
/// backend, the mount manager and the guest channel directory; without any of them it registers nothing that acts, and a hire behaves as
/// before. On by default; it acts only when the VM module has created rows, and each part has a setting.
/// </summary>
public sealed class VmEnvironmentComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-environment",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vms"],
        SoftDependsOn: ["vm-mounts", "vm-transport"],
        Provides: ["vm-environment:convergence"],
        Description: "Starts a hired agent's VM pair and mounts its one host work share into both VMs.",
        Tags: ["vm", "environment"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = VmEnvironmentOptions.Bind(configuration);
        services.TryAddSingleton(options);
        // No volatile default store: the wait list is the provider's (vm-environment-postgres). Without a store the worker idles, a hire is not
        // queued, and health names the missing part.
        services.TryAddSingleton(sp => new EnvironmentConvergenceWaitlist(sp.GetRequiredService<IEnvironmentWaitlistStore>()));

        // Optional ports: when one is missing the converger is not registered and the provisioner is left as the VM module made it.
        services.TryAddSingleton<IAgentEnvironmentConverger>(sp =>
            sp.GetService<IVmStarter>() is { } starter
            && sp.GetService<VmTransport.IGuestChannelDirectory>() is { } channels
            && sp.GetService<VmMounts.Abstractions.IScopedMountStore>() is { } store
            && sp.GetService<VmMounts.Abstractions.IMountManager>() is { } mounts
            && sp.GetService<VmMounts.Abstractions.IWorkShareLayout>() is { } shares
            && sp.GetService<VmMounts.Abstractions.IGuestMountLayoutProvider>() is { } layouts
                ? new AgentEnvironmentConverger(sp.GetRequiredService<IAgentVmDirectory>(), starter, channels, store, mounts, shares, layouts, options)
                : new IdleEnvironmentConverger());
        services.AddHostedServiceOrIdle(
            Manifest.Id,
            "convergence-worker",
            [typeof(IEnvironmentWaitlistStore), typeof(IAgentVmDirectory)],
            sp => new EnvironmentConvergenceService(
                sp.GetRequiredService<IAgentEnvironmentConverger>(),
                sp.GetRequiredService<IAgentVmDirectory>(),
                sp.GetRequiredService<EnvironmentConvergenceWaitlist>(),
                sp.GetRequiredService<VmEnvironmentOptions>(),
                sp.GetRequiredService<ILogger<EnvironmentConvergenceService>>()));

        Decorate<IAgentEnvironmentProvisioner>(services, (sp, inner) =>
            sp.GetService<IEnvironmentWaitlistStore>() is null ? inner : new ConvergingEnvironmentProvisioner(inner, sp.GetRequiredService<EnvironmentConvergenceWaitlist>()));
    }

    // Replaces the registration the VM module made with one that wraps it. The VM module is a dependency, so its registration is already here.
    private static void Decorate<T>(IServiceCollection services, Func<IServiceProvider, T, T> wrap)
        where T : class
    {
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(T) && d.ServiceKey is null);
        if (existing is null)
            return;
        services.Remove(existing);
        services.Add(ServiceDescriptor.Describe(
            typeof(T),
            sp =>
            {
                var inner = existing.ImplementationInstance is T instance ? instance
                    : existing.ImplementationFactory is { } factory ? (T)factory(sp)
                    : (T)ActivatorUtilities.CreateInstance(sp, existing.ImplementationType!);
                return wrap(sp, inner);
            },
            existing.Lifetime));
    }
}
