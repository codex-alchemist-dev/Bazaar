using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// A guest transport provider that runs the real guest agent as a child process of the server (doc 16, "Process guest (dev and test)"). It is for hosts with no
/// hypervisor: development, the cloud box and tests. It has no isolation, so it registers nothing unless <c>Vms:ProcessGuest:Enabled</c> and
/// <c>Vms:ProcessGuest:AcknowledgeNoIsolation</c> are both true, and it refuses to run off Linux.
/// </summary>
public sealed partial class ProcessGuestComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport-process-guest",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vms"],
        SoftDependsOn: ["vm-transport", "vm-mounts", "coding-git"],
        Provides: ["feature:vm-transport-process-guest"],
        Description: "Dev and test guest transport that runs the guest agent as a server child process, with no isolation; off unless acknowledged.",
        Tags: ["vm", "infrastructure", "dev"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        var options = ProcessGuestOptions.From(configuration);
        if (options.Enabled && !options.AcknowledgeNoIsolation)
        {
            // Said once at start, with the key named, so an operator who turned it on without the acknowledgement sees why nothing runs.
            services.AddSingleton<IHostedService>(sp => new NotAcknowledgedNotice(sp.GetRequiredService<ILogger<NotAcknowledgedNotice>>()));
        }

        if (!options.IsActive)
        {
            return;
        }

        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("Vms:ProcessGuest needs a Linux host.");
        }

        services.TryAddSingleton(options);
        services.TryAddSingleton<IGuestProcessLauncher, UnshareGuestProcessLauncher>();
        if (options.ProvisionOnHire)
        {
            // Wraps whatever provisioner the VM module registered: on a host with a backend it changes nothing, with none it records the Linux row.
            // The registrar is the VM module's port; without it (no vms module) the provisioner is left as it is.
            Decorate<IAgentEnvironmentProvisioner>(services, (sp, inner) =>
                sp.GetService<IGuestVmRegistrar>() is { } registrar ? new ProcessGuestProvisioner(inner, registrar) : inner);
        }

        if (options.ProvisionSandboxes)
        {
            // The sandbox port (What If, Playtest) gets the same treatment: with no backend, the sandbox id's Linux row is recorded and a guest started for it.
            Decorate<ISandboxVmProvisioner>(services, (sp, inner) =>
                sp.GetService<IGuestVmRegistrar>() is { } registrar && VmMountsWorkShareLayout.Resolve(sp) is { } layout
                    ? new ProcessGuestSandboxProvisioner(inner, registrar, sp.GetService<IAgentVmDirectory>(), layout)
                    : inner);
        }

        // Built only when the ports other modules supply are registered; otherwise it idles and health says what is missing (order-free: checked at start).
        services.AddHostedServiceOrIdle(
            Manifest.Id,
            "process-guest",
            [typeof(IAgentVmLookup), typeof(IScopedMountStore), typeof(IGuestMountLayoutProvider), typeof(Bazaar.Server.VmMounts.Abstractions.IWorkShareLayout), typeof(GuestChannelRegistrar), typeof(GuestChannelOptions)],
            sp => new ProcessGuestHost(
                sp.GetRequiredService<ProcessGuestOptions>(),
                sp.GetRequiredService<IAgentVmLookup>(),
                sp.GetService<IAgentVmDirectory>(),
                sp.GetRequiredService<IScopedMountStore>(),
                sp.GetRequiredService<IGuestMountLayoutProvider>(),
                VmMountsWorkShareLayout.Resolve(sp)!,
                sp.GetRequiredService<IGuestProcessLauncher>(),
                sp.GetRequiredService<GuestChannelOptions>(),
                sp.GetRequiredService<GuestChannelRegistrar>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ProcessGuestHost>>(),
                sp.GetService<IGuestToolCallHandler>()));
    }

    // Replaces the registration the VM module made with one that wraps it (the same pattern as the environment convergence module).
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

    private sealed partial class NotAcknowledgedNotice(ILogger<NotAcknowledgedNotice> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            LogNotAcknowledged(logger);
            return Task.CompletedTask;
        }

        [LoggerMessage(Level = LogLevel.Warning, Message = "Vms:ProcessGuest:Enabled is true but Vms:ProcessGuest:AcknowledgeNoIsolation is not: the process guest has no isolation and stays off.")]
        private static partial void LogNotAcknowledged(ILogger logger);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
