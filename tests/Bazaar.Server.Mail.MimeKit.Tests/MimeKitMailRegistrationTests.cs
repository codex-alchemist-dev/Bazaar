using Bazaar.Server.Mail;
using Bazaar.Server.Mail.MimeKit;
using Bazaar.Server.Mail.Parsing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.MimeKit.Tests;

public sealed class MimeKitMailRegistrationTests
{
    [Fact]
    public void Registration_resolves_the_parser_and_the_encoder_contracts()
    {
        var services = new ServiceCollection().AddBazaarMailMimeKit();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<MimeMailParser>(provider.GetRequiredService<IMailParser>());
        Assert.IsType<MimeKitOutboundEncoder>(provider.GetRequiredService<IOutboundMimeEncoder>());
    }

    [Fact]
    public void Registration_keeps_a_service_that_was_already_registered()
    {
        var existing = new MimeKitOutboundEncoder();
        var services = new ServiceCollection();
        services.AddSingleton<IOutboundMimeEncoder>(existing);
        services.AddBazaarMailMimeKit();
        using var provider = services.BuildServiceProvider();

        Assert.Same(existing, provider.GetRequiredService<IOutboundMimeEncoder>());
    }
}
