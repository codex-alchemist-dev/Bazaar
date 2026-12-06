using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SealedPassport.Windows;

/// <summary>The sealed-passport-windows provider component. Registers the DACL profile folder provider; nothing on another OS.</summary>
public sealed class SealedPassportWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-passport-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["sealed-passport"],
        Provides: ["sealed-passport:provider:windows"],
        Description: "DACL profile folder provider for sealed Passport profiles; registers nothing on other systems.",
        Tags: ["security", "identity", "provider"]);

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

        services.AddSealedPassportWindows();
    }
}
