using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedGit.Windows;

/// <summary>The Windows provider of the sealed git module (doc 61): owner-only ACL folders and file identity. Registers nothing on another OS.</summary>
public sealed class WindowsSealedGitComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-git-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-git"],
        Provides: ["security:sealed-git:platform"],
        Description: "Windows owner-only ACL folders and file identity for sealed git; registers nothing on other systems.",
        Tags: ["git", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        services.TryAddSingleton<ISealedGitPlatform, WindowsSealedGitPlatform>();
    }
}
