using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedStorage.Windows;

/// <summary>The sealed-storage-windows provider component. It registers the file zeroer for this OS and nothing on another OS, so the host never branches on the OS (doc 03).</summary>
public sealed class SealedStorageWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-storage-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["sealed-storage:provider:windows"],
        Description: "Windows provider for sealed storage that seals and opens protected data on Windows hosts.",
        Tags: ["storage", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WindowsSealedStorageExtensions.AddSecureFileZeroer(services);
    }
}
