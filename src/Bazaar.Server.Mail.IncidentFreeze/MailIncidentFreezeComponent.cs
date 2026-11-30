using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.IncidentFreeze;

/// <summary>
/// Plugs outbound mail into Kodo incident mode (doc 46 section 16.3): registers <see cref="MailIncidentFreeze"/> as a freeze listener and as
/// the send ledger's send gate. Without the incident module nothing calls the listener and the gate always allows.
/// </summary>
public sealed class MailIncidentFreezeComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-incident-freeze",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:freeze:mail"],
        Description: "Holds outbound mail while a Kodo incident is open.",
        Tags: ["observability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<MailIncidentFreeze>("freeze"));

        // Added once: a second call leaves the first registration.
        if (services.Any(d => d.ServiceType == typeof(MailIncidentFreeze)))
        {
            return;
        }

        services.AddSingleton<MailIncidentFreeze>();
        services.AddSingleton<IKodoFreezeListener>(sp => sp.GetRequiredService<MailIncidentFreeze>());
        services.AddSingleton<IMailSendGate>(sp => sp.GetRequiredService<MailIncidentFreeze>());
    }
}
