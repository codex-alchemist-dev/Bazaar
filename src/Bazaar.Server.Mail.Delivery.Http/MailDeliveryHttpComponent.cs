using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Delivery.Http;

/// <summary>
/// The owner-only HTTP routes that list and manually re-queue exhausted held inbound mail and failed outbound mail (doc 22, PROPOSED). The host
/// maps them through <see cref="MailDeliveryRequeueRoutes.MapBazaarMailDeliveryRequeueRoutes"/>; this class declares the manifest and the health probe.
/// </summary>
public sealed class MailDeliveryHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-delivery-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["mail-delivery", "mail-delivery-postgres", "identity"],
        Provides: ["mail:delivery-requeue-routes:http"],
        EnabledByDefault: false,
        Description: "Owner-only HTTP routes to list and manually re-queue exhausted held inbound mail and failed outbound mail.",
        Tags: ["mail", "delivery", "http"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, MailDeliveryHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<IMailRequeueStore>("requeue-store"));
    }
}
