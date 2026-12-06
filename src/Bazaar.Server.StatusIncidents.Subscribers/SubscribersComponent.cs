using Bazaar.Server.Mail.Delivery;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.StatusIncidents.Subscribers;

/// <summary>
/// The optional, operator-managed email list for incident updates (doc 77 section 4.3). There is no public sign-up form, because a public
/// form would be an interactive public browser page (CLAUDE.md) and the list is personal data of non-members. The list lives behind
/// <see cref="ISubscriberStore"/> (no store is shipped, so the default binding throws) and mail goes through doc 22's external path or
/// not at all. Off by default.
/// </summary>
public sealed class SubscribersComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-incidents-subscribers",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["status-incidents"],
        SoftDependsOn: ["email", "mail-delivery"],
        Provides: ["feature:status-incidents-subscribers"],
        EnabledByDefault: false,
        Description: "Operator-managed email list that receives public incident updates through the external mail path. No public sign-up form.",
        Tags: ["status", "email", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISubscriberStore>(_ => throw new InvalidOperationException(
            "No ISubscriberStore is bound. Bind a store provider for the status subscriber list."));
        services.TryAddSingleton<ISubscriberList, SubscriberList>();
        services.TryAddSingleton<ISubscriberMailSender>(sp =>
        {
            // The mail path is used only when the mail contracts are bound and the operator named a valid sender mailbox.
            var from = MailPathSubscriberSender.ParseFrom(configuration[MailPathSubscriberSender.FromAddressKey]);
            var gate = sp.GetService<IOutboundTierGate>();
            var backends = sp.GetService<IOutboundBackendResolver>();
            return from is not null && gate is not null && backends is not null
                ? new MailPathSubscriberSender(from, gate, backends)
                : new UnavailableSubscriberMailSender();
        });
        services.TryAddSingleton<SubscriberNotifier>();
        services.AddSingleton<IHostedService, SubscriberNotifierService>();
    }
}
