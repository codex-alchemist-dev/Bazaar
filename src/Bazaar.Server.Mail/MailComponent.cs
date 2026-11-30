using Bazaar.Server.ReaderSessions;
using Bazaar.Server.Mail.Inbound;
using Bazaar.Server.Mail.Quarantine;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail;

/// <summary>
/// The external mail subsystem as a Bazaar Component (docs/design/22-email-subsystem.md). Owns the <c>mail</c> migration namespace.
/// Only external mail uses it: internal agent coordination stays in GCs.
/// </summary>
/// <remarks>
/// Registers the neutral send ledger. The parser and the outbound MIME encoder come from the MimeKit provider, and the back ends
/// from their own provider projects; the host composes those. The inbound and outbound pipelines and the quarantine store are later
/// work packages (doc 22 WP3 to WP12). Add registrations here as they land, so the component stays the single owner of its services.
/// </remarks>
public sealed class MailComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["reader-sessions"],
        Provides: ["feature:mail"],
        Description: "External mail subsystem that owns the mail ledger and send path, with back ends plugged in as providers. Internal coordination stays in GCs.",
        Tags: ["mail", "integration"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<ISendLedger>("send-ledger"),
            ModuleProbe.Resolves<IMailTriage>("triage"),
            ModuleProbe.Resolves<IInboundMailSink>("inbound-sink"));
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<ISendLedger, SendLedger>();
        // Inbound mail text goes to a reader session; the actor sees the validated mail_triage fields only (doc 22 step 5, doc 15).
        services.AddSingleton(MailTriageSchema.Schema);
        services.TryAddSingleton<IMailTriage>(sp => new MailTriage(sp.GetRequiredService<IHandoverIntake>(), sp.GetRequiredService<ReaderRouteSettings>()));

        // The inbound pipeline and the quarantine (doc 22). Quarantine is always on: nothing here reads a setting that can switch it
        // off, and the optional scam-baiting module is never consulted. A settings adapter may replace the options, which can only tighten.
        // The durable IMailQuarantineStore comes from Bazaar.Server.Mail.Postgres, composed by the host. No in-memory store is registered here.
        services.TryAddSingleton(new InboundQuarantineOptions());
        services.TryAddSingleton<IInboundQuarantineService, InboundQuarantineService>();
        services.TryAddSingleton<IInboundMailSink, InboundMailSink>();
    }
}
