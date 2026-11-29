using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.ScamBait;

/// <summary>
/// Composition point for the optional scam-baiting protocol. <see cref="BaitProtocolGate"/> is a static decision rule with no
/// services, so nothing is registered. The method exists so the host composes every mail provider the same way (doc 22 WP11).
/// </summary>
public static class ScamBaitMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailScamBait(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
