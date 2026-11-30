using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Bazaar.Client.Core;
using Bazaar.Contracts.Panes;

[assembly: AvaloniaTestApplication(typeof(Bazaar.Client.Mail.Tests.TestAppBuilder))]

namespace Bazaar.Client.Mail.Tests;

/// <summary>Builds the Avalonia application for headless tests: no display server is needed.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

internal static class MailTestSupport
{
    public static PaneDescriptor Descriptor(string kind, string modelJson) =>
        new(kind, "server title", string.Empty, JsonElement.Parse(modelJson));

    public const string QuarantineModel = """
        {"digest":{"held":3,"released":1,"purged":2,"reported":0,"date":"2026-11-30",
          "topSenderDomains":[{"domain":"bad.example","count":2},{"domain":"worse.example","count":1}]},
         "items":[
           {"senderDomain":"bad.example","reasonCodes":["spf_fail","scam_bait"],"authResult":"spf=fail dkim=none","receivedAt":"2026-11-30T09:15:00Z","state":"held"},
           {"senderDomain":"worse.example","reasonCodes":[],"authResult":"none","receivedAt":"2026-11-29T01:00:00Z","state":"released"}]}
        """;

    public const string MailboxModel = """
        {"messages":[
          {"from":"alice@example.org","subject":"Hello","receivedAt":"2026-11-30T08:00:00Z","text":"Line one\nLine two","links":["https://example.org/a?b=1","javascript:alert(1)"]},
          {"from":"bob@example.org","subject":"","receivedAt":"2026-11-30T08:30:00Z","text":"No links here"}]}
        """;

    public const string ApprovalModel = """
        {"from":"agent@company.example","recipients":["a@example.org","b@example.org"],"subject":"Quote","body":"Please find the quote.\nThanks","footerPreview":"-- sent by an agent","reason":"The draft was written after reading untrusted mail.","approvalId":"appr-42"}
        """;

    public const string DnsModel = """
        {"domain":"company.example","rows":[
          {"kind":"Spf","status":"Pass","detail":"SPF record found."},
          {"kind":"Dkim","status":"Warn","detail":"Selector could not be checked.","fix":"Publish the selector record."},
          {"kind":"Dmarc","status":"Fail","detail":"No DMARC record.","fix":"Add a DMARC TXT record."},
          {"kind":"Ptr","status":"NotApplicable","detail":"Not self-hosted."}]}
        """;
}
