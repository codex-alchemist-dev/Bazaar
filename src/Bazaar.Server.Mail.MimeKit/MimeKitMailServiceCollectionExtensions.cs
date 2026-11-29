using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.MimeKit;

/// <summary>Registers the MimeKit provider's parser and outbound encoder. The host composes this; the neutral mail core never calls it.</summary>
public static class MimeKitMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailMimeKit(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailParser, MimeMailParser>();
        services.TryAddSingleton<IOutboundMimeEncoder, MimeKitOutboundEncoder>();
        return services;
    }
}
