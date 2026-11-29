using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Cloudflare;

/// <summary>
/// Composition point for the Cloudflare Email Routing back end. <see cref="HttpsSenderBackend"/> and <see cref="SignedQueueReceiver"/>
/// take per-domain arguments (domain, HTTP client, sender endpoint, queue key), which the operator's setup supplies, so nothing is
/// registered here yet. The method exists so the host composes every mail provider the same way (doc 22 WP8).
/// </summary>
public static class CloudflareMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailCloudflare(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
