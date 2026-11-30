using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The built-in SMTP server as a Bazaar component (Provider, doc 22 WP9). It contributes the <c>mail.builtin.*</c> settings. The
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
        Provides: ["mail:provider:builtin"],
        Description: "Built-in SMTP receive and submission for the mail subsystem. Needs a mailbox store and a TLS certificate.",
        Tags: ["mail", "smtp"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, BuiltInMailSettingContribution>();
    }
}
