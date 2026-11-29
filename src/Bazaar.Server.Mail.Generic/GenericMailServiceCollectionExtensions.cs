using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Generic;

/// <summary>
/// Composition point for the generic IMAP/SMTP back end. <see cref="ImapSmtpBackend"/> takes per-domain arguments (domain,
/// backend id, footer, endpoints), which the operator's setup supplies, so nothing is registered here yet. The method exists
/// so the host composes every mail provider the same way; registrations land with the setup wizard (doc 22 WP7).
/// </summary>
public static class GenericMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailGeneric(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services;
    }
}
