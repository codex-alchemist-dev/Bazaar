using Bazaar.Server.Mail;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Tests;

public sealed class MailComponentTests
{
    [Fact]
    public void Manifest_names_the_mail_migration_namespace()
    {
        var manifest = new MailComponent().Manifest;

        Assert.Equal("mail", manifest.Id);
        Assert.Equal("mail", manifest.MigrationNamespace);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
    }

    [Fact]
    public void Component_orders_on_its_own_with_no_dependencies()
    {
        var ordered = ComponentGraph.Order([new MailComponent().Manifest]);

        Assert.Single(ordered);
        Assert.Equal("mail", ordered[0].Id);
    }

    [Fact]
    public void Component_registers_the_neutral_send_ledger()
    {
        var services = new ServiceCollection();
        new MailComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<SendLedger>(provider.GetRequiredService<ISendLedger>());
    }
}
