using Bazaar.Server.Modules.Health;
using Bazaar.Server.Notifications;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// The Firebase Cloud Messaging wake sender as a Bazaar Component (docs/design/94, PROPOSED; doc 02 C41). It is a provider: it
/// depends on the notification registry. The module is enabled by default and registers its channel only when its settings are
/// present; when they are not, it registers nothing and the registry never sees it.
/// </summary>
public sealed class FcmNotificationsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "notifications-fcm",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["notifications"],
        Provides: ["push:fcm"],
        Description: "Firebase Cloud Messaging push provider for content-free Android wake-ups.",
        Tags: ["notifications", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        var options = new FcmOptions(configuration[FcmOptions.ProjectIdSetting], configuration[FcmOptions.ServiceAccountFileSetting]);

        // Not configured: nothing is registered, so the channel is skipped and FcmOptions.Validate never runs.
        if (!FcmWakeChannelOwner.IsConfigured(options))
        {
            return;
        }

        services.AddSingleton(_ => new FcmWakeChannelOwner(options));
        services.AddSingleton<IChannel>(sp => sp.GetRequiredService<FcmWakeChannelOwner>().Channel);
    }
}
