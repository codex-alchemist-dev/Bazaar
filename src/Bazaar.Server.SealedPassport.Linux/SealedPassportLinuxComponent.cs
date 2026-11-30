using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedPassport.Linux;

/// <summary>The sealed-passport-linux provider component. Registers the Unix-mode profile folder provider; nothing on another OS.</summary>
public sealed class SealedPassportLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-passport-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-passport"],
        Provides: ["sealed-passport:provider:linux"],
        Description: "Unix-mode profile folder provider for sealed Passport profiles; registers nothing on other systems.",
        Tags: ["security", "identity", "provider"]);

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

        services.AddSealedPassportLinux();
    }
}
