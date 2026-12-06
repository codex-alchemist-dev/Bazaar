using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Notifications;

/// <summary>
/// The notification channel registry as a Bazaar Component (docs/design/94-notifications-channel-registry.md, PROPOSED). It
/// registers <see cref="INotificationChannelRegistry"/> and its receipt store. A provider module adds its channel by registering
/// an <see cref="IChannel"/> service; a provider that is not configured registers none, so it is skipped.
/// </summary>
/// <remarks>
/// The receipt store is process-local for now. Doc 94 leaves receipt persistence to Bazaar, and no decision names a store yet.
/// </remarks>
public sealed class NotificationsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "notifications",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["notifications:registry"],
        Description: "Push notification registry: the feature that routes wake-ups to the channels each device accepts.",
        Tags: ["notifications", "feature"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<IReceiptStore, InMemoryReceiptStore>();
        services.TryAddSingleton<INotificationChannelRegistry>(CreateRegistry);
    }

    /// <summary>Builds the registry and registers every channel the host provides. A duplicate channel id fails the start.</summary>
    private static INotificationChannelRegistry CreateRegistry(IServiceProvider services)
    {
        var registry = new NotificationChannelRegistry(services.GetRequiredService<IReceiptStore>());
        foreach (var channel in services.GetServices<IChannel>())
        {
            registry.Register(channel);
        }

        return registry;
    }
}
