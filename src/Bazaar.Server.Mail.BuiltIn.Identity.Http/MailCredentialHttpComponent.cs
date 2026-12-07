using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Http;

/// <summary>
/// The owner-only HTTP routes that issue, list and revoke built-in mail server mailbox credentials (doc 22 WP9, PROPOSED). The host
/// maps them through <see cref="MailCredentialRoutes.MapBazaarMailCredentialRoutes"/>; this class declares the manifest and the health probe.
/// </summary>
public sealed class MailCredentialHttpComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin-identity-http",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["mail-builtin-identity"],
        Provides: ["mail:credential-routes:http"],
        Description: "Owner-only HTTP routes to issue, list and revoke built-in mail server mailbox credentials.",
        Tags: ["mail", "identity", "http"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, MailCredentialHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<IMailboxCredentialService>("credential-service"));
    }
}
