using Bazaar.Server.Modules.Health;
using Bazaar.Server.Notifications;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Notifications.UnifiedPush;

/// <summary>
/// The UnifiedPush wake sender as a Bazaar Component (docs/design/94, PROPOSED; doc 02 C41, ntfy as the self-hosted distributor).
/// It is a provider: it depends on the notification registry and registers the UnifiedPush channel.
/// </summary>
/// <remarks>
/// Doc 94 names no enable setting for this channel, and the channel has no required operator setting: its one option,
/// <see cref="UnifiedPushOptions.AllowHttp"/>, defaults to the safe value. So the channel is always registered, with the defaults.
/// </remarks>
public sealed class UnifiedPushNotificationsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "notifications-unifiedpush",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["notifications"],
        Provides: ["push:unifiedpush"],
        Description: "UnifiedPush and ntfy push provider for content-free Android wake-ups.",
        Tags: ["notifications", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IChannel>(_ => new UnifiedPushWakeChannel(new ChannelId(NotificationChannelIds.PushUnifiedPush), new UnifiedPushOptions()));
    }
}
