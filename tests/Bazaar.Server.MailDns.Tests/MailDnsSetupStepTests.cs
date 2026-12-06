using Cdax.Setup;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.MailDns.Tests;

public sealed class MailDnsSetupStepTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SetupApplyContext _context = new("hash", SetupEntryPath.Cli, "operator", null, null, SetupStateSnapshot.Empty, []);

    private static SetupPlan Plan(bool enabled) => new() { Email = new SetupEmailSection { Enabled = enabled, Backend = enabled ? "imap_smtp" : string.Empty } };

    private sealed class FixedSource(MailDnsRequest? request) : IMailDnsRequestSource
    {
        public int Calls { get; private set; }

        public Task<MailDnsRequest?> GetAsync(string backend, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(request);
        }
    }

    [Fact]
    public async Task Email_off_does_nothing()
    {
        var source = new FixedSource(new MailDnsRequest("example.com", MailDnsBackendKind.Generic));
        var step = new MailDnsSetupStep(new MailDnsChecker(new StubDnsResolver()), source);
        var result = await step.ApplyAsync(Plan(false), _context, Ct);
        Assert.True(result.Succeeded);
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task Email_on_without_domain_succeeds_and_says_so()
    {
        var step = new MailDnsSetupStep(new MailDnsChecker(new StubDnsResolver()), new FixedSource(null));
        var result = await step.ApplyAsync(Plan(true), _context, Ct);
        Assert.True(result.Succeeded);
        Assert.Contains("No mail domain", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failing_dns_still_succeeds_and_reports_counts_and_fixes()
    {
        var step = new MailDnsSetupStep(new MailDnsChecker(new StubDnsResolver()), new FixedSource(new MailDnsRequest("example.com", MailDnsBackendKind.Generic)));
        var result = await step.ApplyAsync(Plan(true), _context, Ct);
        Assert.True(result.Succeeded);
        Assert.Contains("example.com", result.Message, StringComparison.Ordinal);
        Assert.Contains("2 fail", result.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Step_metadata_and_component_registration()
    {
        var step = new MailDnsSetupStep(new MailDnsChecker(new StubDnsResolver()), new FixedSource(null));
        Assert.Equal(110, step.Order);
        Assert.Contains("email", step.Covers);

        var services = new ServiceCollection();
        new MailDnsComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        Assert.IsType<MailDnsSetupStep>(Assert.Single(provider.GetServices<ISetupStep>()));
        Assert.IsType<DnsClientResolver>(provider.GetRequiredService<IDnsResolver>());
        Assert.Equal("mail-dns", MailDnsComponent.ManifestDefinition.Id);
    }
}
