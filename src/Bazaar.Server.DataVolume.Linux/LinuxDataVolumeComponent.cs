using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DataVolume.Linux;

/// <summary>
/// The Linux data volume module (doc 63 section 3). It adds the <c>luks2</c> status reader and the privileged operator to the
/// data volume module, and only on Linux; on any other host it registers nothing.
/// </summary>
public sealed class LinuxDataVolumeComponent : ICdaxModule
{
    /// <summary>The longest one <c>cryptsetup</c>/<c>mkfs</c>/<c>mount</c> run may take (a time span or whole seconds; default ten minutes).</summary>
    internal const string CommandTimeoutKey = "Bazaar:DataVolume:CommandTimeout";

    /// <summary>Characters kept from each stream of one command; a command that writes more is killed (default 1 Mi).</summary>
    internal const string CommandOutputMaxCharsKey = "Bazaar:DataVolume:CommandOutputMaxChars";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "data-volume-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["data-volume"],
        Provides: ["storage:data-volume:luks2"],
        Description: "Linux provider for the encrypted data volume, which unlocks it and reports its LUKS2 status.",
        Tags: ["storage", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        if (!OperatingSystem.IsLinux())
            return;

        services.AddSingleton<IDataVolumeProvider>(_ => new Luks2DataVolumeProvider());
        var limits = Bazaar.Server.Processes.BoundedProcessOptions.FromSettings(
            configuration[CommandTimeoutKey],
            configuration[CommandOutputMaxCharsKey],
            ProcessCommandRunner.DefaultLimits);
        services.AddSingleton<IDataVolumeOperator>(_ => new Luks2DataVolumeOperator(limits));
    }
}
