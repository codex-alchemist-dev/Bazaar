using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedStorage.Linux;

/// <summary>The sealed-storage-linux provider component. It registers the file zeroer for this OS and nothing on another OS, so the host never branches on the OS (doc 03).</summary>
public sealed class SealedStorageLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-storage-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["sealed-storage:provider:linux"],
        Description: "Linux provider for sealed storage that seals and opens protected data on Linux hosts.",
        Tags: ["storage", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        LinuxSealedStorageExtensions.AddSecureFileZeroer(services);
    }
}
