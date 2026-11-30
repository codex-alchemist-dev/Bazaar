using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Parsing;
using Bazaar.Server.Mail.Quarantine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.Tests.Quarantine;

/// <summary>
/// The always-on inbound quarantine (doc 22 inbound flow steps 2 to 4 and 7; doc 45 section 1.11: scam mail is quarantined without
/// the optional protocol). Nothing here composes the scam-baiting module, which is the point.
/// </summary>
public sealed class InboundQuarantinePipelineTests
{
    private static readonly MailboxRef _box = new("example.org", "agent-01");

    private static readonly ParsedMail _clean = new(
        MessageId: "<clean-1@example.net>", FromAddress: "alice@example.net", Subject: "Meeting notes",
        TextBody: "Hello, the notes from today are attached in the shared folder.", HtmlBody: null, Attachments: [],
        AutoSubmitted: false, PartCount: 1, MaxDepthSeen: 1,
        AuthenticationResults: new Dictionary<string, string> { ["Authentication-Results"] = "mx; spf=pass; dkim=pass; dmarc=pass" });

    private static readonly ParsedMail _scam = _clean with
    {
        MessageId = "<scam-1@example.net>",
        FromAddress = "barrister@example.net",
        Subject = "URGENT AND CONFIDENTIAL business proposal",
        TextBody = "Dear beneficiary, as next of kin you inherit 12 million United States dollars. Pay a small processing fee.",
    };

    private static (IInboundMailSink Sink, IMailQuarantineStore Store) Compose(ParsedMail parsed, InboundQuarantineOptions? options = null)
    {
        var services = new ServiceCollection();
        new MailComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IMailParser>(new FixedParser(parsed));
        services.AddSingleton<IMailQuarantineStore, InMemoryMailQuarantineStore>();
        if (options is not null)
        {
            services.AddSingleton(options);
        }

        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IInboundMailSink>(), provider.GetRequiredService<IMailQuarantineStore>());
    }

    private static RawMail Raw(int bytes = 1024) => new("backend-1", _box, new byte[bytes], DateTimeOffset.Parse("2026-11-30T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public async Task Scam_mail_is_quarantined_with_no_protocol_composed_at_all()
    {
        var (sink, store) = Compose(_scam);

        var result = await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(InboundDisposition.Quarantined, result.Disposition);
        Assert.Contains(QuarantineReason.ScamSuspected, result.Decision.Reasons);
        Assert.Null(result.Parsed);
        var held = Assert.Single(await store.ListHeldAsync(10, TestContext.Current.CancellationToken));
        Assert.Equal("example.net", held.SenderDomain);
        Assert.Equal(1, await store.CountHeldAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Clean_mail_is_delivered_and_nothing_is_held()
    {
        var (sink, store) = Compose(_clean);

        var result = await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(InboundDisposition.Delivered, result.Disposition);
        Assert.Empty(result.Decision.Reasons);
        Assert.Equal(0, await store.CountHeldAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_held_entry_is_metadata_only()
    {
        var (sink, store) = Compose(_scam);
        await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        var held = Assert.Single(await store.ListHeldAsync(10, TestContext.Current.CancellationToken));

        var fields = typeof(MailQuarantineEntry).GetProperties().Select(p => p.Name).ToArray();
        Assert.DoesNotContain(fields, name => name.Contains("Body", StringComparison.OrdinalIgnoreCase) || name.Contains("Subject", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("processing fee", held.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_repeated_message_id_is_held_once()
    {
        var (sink, store) = Compose(_scam);

        await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);
        await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(1, await store.CountHeldAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_message_that_breaks_a_parse_limit_is_held_never_partly_processed()
    {
        var services = new ServiceCollection();
        new MailComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IMailParser>(new ThrowingParser());
        services.AddSingleton<IMailQuarantineStore, InMemoryMailQuarantineStore>();
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<IInboundMailSink>().AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(InboundDisposition.Quarantined, result.Disposition);
        Assert.Equal(1, await provider.GetRequiredService<IMailQuarantineStore>().CountHeldAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Auto_submitted_mail_is_dropped_not_held()
    {
        var (sink, store) = Compose(_clean with { AutoSubmitted = true });

        var result = await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(InboundDisposition.Dropped, result.Disposition);
        Assert.Equal(0, await store.CountHeldAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Auth_failure_in_the_header_is_held()
    {
        var failed = _clean with { AuthenticationResults = new Dictionary<string, string> { ["Authentication-Results"] = "mx; spf=fail; dkim=pass" } };
        var (sink, _) = Compose(failed);

        var result = await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Contains(QuarantineReason.AuthenticationFailed, result.Decision.Reasons);
    }

    [Fact]
    public async Task A_setting_can_tighten_the_thresholds_but_never_loosen_them()
    {
        var loosened = new InboundQuarantineOptions { MaxMessageBytes = long.MaxValue, MaxAttachments = int.MaxValue };
        var (looseSink, _) = Compose(_clean, loosened);
        var tightened = new InboundQuarantineOptions { MaxMessageBytes = 512 };
        var (tightSink, _) = Compose(_clean, tightened);

        var oversize = await looseSink.AcceptAsync(Raw(10_485_760 + 1), TestContext.Current.CancellationToken);
        var small = await tightSink.AcceptAsync(Raw(1024), TestContext.Current.CancellationToken);

        Assert.Contains(QuarantineReason.OversizeMessage, oversize.Decision.Reasons);
        Assert.Contains(QuarantineReason.OversizeMessage, small.Decision.Reasons);
    }

    [Fact]
    public async Task No_option_value_switches_scam_quarantine_off()
    {
        var extremes = new InboundQuarantineOptions { MaxMessageBytes = long.MaxValue, MaxAttachments = int.MaxValue };
        var (sink, _) = Compose(_scam, extremes);

        var result = await sink.AcceptAsync(Raw(), TestContext.Current.CancellationToken);

        Assert.Equal(InboundDisposition.Quarantined, result.Disposition);
    }

    [Fact]
    public void The_mail_core_does_not_reference_the_scam_baiting_module()
    {
        var referenced = typeof(MailComponent).Assembly.GetReferencedAssemblies().Select(a => a.Name);

        Assert.DoesNotContain("Bazaar.Server.Mail.ScamBait", referenced);
    }

    [Fact]
    public void Component_registers_the_inbound_sink_and_the_quarantine_service()
    {
        var services = new ServiceCollection();
        new MailComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton<IMailParser>(new FixedParser(_clean));
        services.AddSingleton<IMailQuarantineStore, InMemoryMailQuarantineStore>();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InboundMailSink>(provider.GetRequiredService<IInboundMailSink>());
        Assert.IsType<InboundQuarantineService>(provider.GetRequiredService<IInboundQuarantineService>());
        Assert.IsType<InMemoryMailQuarantineStore>(provider.GetRequiredService<IMailQuarantineStore>());
    }

    private sealed class FixedParser(ParsedMail parsed) : IMailParser
    {
        public ParsedMail Parse(ReadOnlyMemory<byte> raw) => parsed;
    }

    private sealed class ThrowingParser : IMailParser
    {
        public ParsedMail Parse(ReadOnlyMemory<byte> raw) => throw new MailLimitException("parts", "too many parts");
    }
}
