using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume.Windows;

/// <summary>
/// The Windows data volume provider module (doc 63 section 3, <c>bitlocker-vhdx</c>). On Windows it registers the unprivileged
/// provider the start guard uses and the privileged operator the volume unit and setup use; on any other OS it registers nothing.
/// The Windows service host, the status pipe's hosting and the <c>volume</c> subcommands belong to the host.
/// </summary>
public sealed class WindowsDataVolumeComponent : ICdaxModule
{
    /// <summary>The same operator settings as the Linux module (<c>Bazaar:DataVolume:CommandTimeout</c>, <c>CommandOutputMaxChars</c>).</summary>
    internal const string CommandTimeoutKey = "Bazaar:DataVolume:CommandTimeout";
    internal const string CommandOutputMaxCharsKey = "Bazaar:DataVolume:CommandOutputMaxChars";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "data-volume-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["data-volume"],
        Provides: ["storage:data-volume:provider:bitlocker-vhdx"],
        Description: "Windows provider for the encrypted data volume, using a BitLocker VHDX container.",
        Tags: ["storage", "security", "provider"]);

    private readonly Func<bool> _isWindows;

    public WindowsDataVolumeComponent()
        : this(OperatingSystem.IsWindows)
    {
    }

    /// <summary>Tests inject the platform check, so the Windows wiring can be composed on a Linux runner. Production uses the parameterless constructor.</summary>
    internal WindowsDataVolumeComponent(Func<bool> isWindows) => _isWindows = isWindows;

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        if (!_isWindows())
            return;

        // The injected guard replaces OperatingSystem.IsWindows(), which the platform analyser tracks; production passes exactly that.
#pragma warning disable CA1416
        var limits = Bazaar.Server.Processes.BoundedProcessOptions.FromSettings(
            configuration[CommandTimeoutKey],
            configuration[CommandOutputMaxCharsKey],
            ProcessCommandRunner.DefaultLimits);
        services.AddSingleton<ICommandRunner>(_ => new ProcessCommandRunner(limits));
        services.AddSingleton<IBitLockerVolumes, PowerShellBitLockerVolumes>();
        services.AddSingleton<IVirtualDisks, DiskpartVirtualDisks>();
        services.AddSingleton<IMountPointReader, NativeMountPointReader>();
        services.AddSingleton<IVolumeStatusChannel>(_ => new NamedPipeVolumeStatusChannel());
        services.AddSingleton<IDataVolumeProvider>(provider => new BitLockerVhdxDataVolumeProvider(
            provider.GetRequiredService<IMountPointReader>(),
            provider.GetRequiredService<IVolumeStatusChannel>()));
        services.AddSingleton<IDataVolumeOperator>(provider => new BitLockerVhdxDataVolumeOperator(
            provider.GetRequiredService<IVirtualDisks>(),
            provider.GetRequiredService<IBitLockerVolumes>(),
            provider.GetRequiredService<IMountPointReader>(),
            provider.GetRequiredService<ICommandRunner>()));
#pragma warning restore CA1416
    }
}
