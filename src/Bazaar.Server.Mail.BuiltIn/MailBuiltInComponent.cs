using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The built-in SMTP and IMAP server as a Bazaar component (Provider, doc 22 WP9). It contributes the <c>mail.builtin.*</c> settings. The
/// listener services are registered by <see cref="MailBuiltInServiceCollectionExtensions.AddBazaarMailBuiltIn"/>, which the host calls
/// like it calls the other mail providers.
/// </summary>
public sealed class MailBuiltInComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["mail"],
        Provides: ["mail:provider:builtin"],
        Description: "Built-in SMTP receive, SMTP submission and IMAP read side for the mail subsystem. Needs a mailbox store and a TLS certificate.",
        Tags: ["mail", "smtp", "imap"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, BuiltInMailSettingContribution>();
        // Doc 46 section 10: the module reports its own health (a missing certificate shows as failing), not the manifest-derived one.
        services.TryAddSingleton<BuiltInMailState>();
        services.AddSingleton<IModuleHealth>(sp => new BuiltInMailHealth(sp.GetRequiredService<BuiltInMailState>()));
    }
}
