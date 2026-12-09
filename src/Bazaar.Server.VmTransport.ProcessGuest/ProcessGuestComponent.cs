using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmMounts.Abstractions;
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
        DependsOn: [],
        SoftDependsOn: ["vm-transport", "vm-mounts", "vms", "coding-git"],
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
        // Built only when the ports other modules supply are registered; otherwise it idles and health says what is missing (order-free: checked at start).
        services.AddHostedServiceOrIdle(
            Manifest.Id,
            "process-guest",
            [typeof(IAgentVmLookup), typeof(IScopedMountStore), typeof(IGuestMountLayoutProvider), typeof(HostWorkShareLayout), typeof(GuestChannelRegistrar), typeof(GuestChannelOptions)],
            sp => new ProcessGuestHost(
                sp.GetRequiredService<ProcessGuestOptions>(),
                sp.GetRequiredService<IAgentVmLookup>(),
                sp.GetRequiredService<IScopedMountStore>(),
                sp.GetRequiredService<IGuestMountLayoutProvider>(),
                sp.GetRequiredService<HostWorkShareLayout>(),
                sp.GetRequiredService<IGuestProcessLauncher>(),
                sp.GetRequiredService<GuestChannelOptions>(),
                sp.GetRequiredService<GuestChannelRegistrar>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ProcessGuestHost>>()));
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
