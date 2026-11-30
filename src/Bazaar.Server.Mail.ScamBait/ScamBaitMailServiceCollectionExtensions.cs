using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.ScamBait;

/// <summary>
/// Composition point for the optional scam-baiting protocol (doc 22 WP11). Registers <see cref="IBaitProtocolService"/> over
/// <see cref="BaitProtocolGate"/>. The switch comes from the settings store (<c>security.scam_mail.protocol_enabled</c>, off by
/// default), and the acknowledgement from <see cref="IBaitAcknowledgementSource"/>. Quarantine does not use any of this.
/// </summary>
public static class ScamBaitMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailScamBait(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IBaitEnabledSource, SettingStoreBaitEnabledSource>();
        services.TryAddSingleton<IBaitAcknowledgementSource, NoBaitAcknowledgementSource>();
        services.TryAddSingleton<IBaitProtocolService, BaitProtocolService>();
        return services;
    }
}
