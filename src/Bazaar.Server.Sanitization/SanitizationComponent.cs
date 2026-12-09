using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Sanitization;

/// <summary>
/// Text sanitization as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md). The component declares the manifest only: the host still registers this feature's services itself, so this
/// adds no behaviour.
/// </summary>
public sealed class SanitizationComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sanitization",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:sanitization"],
        Description: "Redacts secrets, email addresses, quoted text and vault paths from text, using fixed rules and caller-supplied terms.",
        Tags: ["safety", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
    }
}
