using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.MimeKit.Imap;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.MimeKit;

/// <summary>Registers the MimeKit provider's parser, outbound encoder and IMAP structure and part readers. The host composes this; the neutral mail core never calls it.</summary>
public static class MimeKitMailServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarMailMimeKit(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailParser, MimeMailParser>();
        services.TryAddSingleton<IOutboundMimeEncoder, MimeKitOutboundEncoder>();
        // The built-in IMAP server reads ENVELOPE and BODYSTRUCTURE through this seam; without it the server answers the minimal structure.
        services.TryAddSingleton<IImapMessageStructureReader, MimeKitImapStructureReader>();
        // The same server serves BODY[n] and the other numbered sections through this one.
        services.TryAddSingleton<IImapMessagePartReader, MimeKitImapPartReader>();
        return services;
    }
}
