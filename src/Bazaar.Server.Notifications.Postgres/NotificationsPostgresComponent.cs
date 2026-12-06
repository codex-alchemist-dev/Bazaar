using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Notifications.Postgres;

/// <summary>
/// The Postgres provider of the notifications module: it keeps delivery receipts in <c>notification_receipt</c> so a repeated
/// idempotency key still returns the first receipt after a restart (docs/design/94-notifications-channel-registry.md).
/// Declares identity and edges only; the store is registered by host composition through <see cref="NotificationsPostgresRegistration"/>.
/// </summary>
public sealed class NotificationsPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "notifications-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["notifications"],
        Provides: ["feature:notifications-postgres"],
        Description: "Postgres provider for the notifications module, which keeps delivery receipts in PostgreSQL.",
        Tags: ["notifications", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}
