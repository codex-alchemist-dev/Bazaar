using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// The Identity-side mailbox credentials for the built-in mail server (Provider, doc 22 WP9 "Mailbox auth port"; PROPOSED). It supplies
/// the real <see cref="IMailboxAuthenticator"/> in place of the deny-all default, and the owner-checked
/// <see cref="IMailboxCredentialService"/>. Without this module the built-in mail server still loads and receives; every submission
/// login is refused. The services are registered by <see cref="MailBuiltInIdentityServiceCollectionExtensions.AddBazaarMailBuiltInIdentity"/>.
/// </summary>
public sealed class MailBuiltInIdentityComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin-identity",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["mail-builtin", "identity", "secrets"],
        Provides: ["mail:mailbox-authenticator:identity"],
        Description: "Per-mailbox app credentials for the built-in mail server: hashed, revocable, rate-limited and audited through Identity.",
        Tags: ["mail", "identity", "credentials"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<ISecretStore>("secret-store"),
            ModuleProbe.Resolves<IIdentityAudit>("identity-audit"),
            ModuleProbe.Resolves<IMailboxCredentialStore>("credential-store"));
    }
}

/// <summary>Composition point for the Identity-side mailbox credentials, called by the host after the built-in mail server's own.</summary>
public static class MailBuiltInIdentityServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IdentityMailboxAuthenticator"/> as the <see cref="IMailboxAuthenticator"/> and the
    /// <see cref="IMailboxCredentialService"/>. It replaces the deny-all default in either call order. Without an
    /// <see cref="IMailboxCredentialStore"/> (the Postgres provider), a secret store or an audit seam, the module still loads and
    /// denies every login and refuses every issue; it never fails the host.
    /// </summary>
    public static IServiceCollection AddBazaarMailBuiltInIdentity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IMailboxCredentialStore, UnavailableMailboxCredentialStore>();
        services.TryAddSingleton(sp => MailboxCredentialOptions.From(sp.GetService<IConfiguration>()));
        services.TryAddSingleton(sp => IdentityMailboxAuthenticator.Create(
            sp.GetRequiredService<IMailboxCredentialStore>(),
            sp.GetService<ISecretStore>(),
            sp.GetService<IIdentityAudit>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<MailboxCredentialOptions>(),
            sp.GetRequiredService<ILogger<IdentityMailboxAuthenticator>>()));
        services.TryAddSingleton<IMailboxCredentialService>(sp => sp.GetRequiredService<IdentityMailboxAuthenticator>());

        // Replace, not TryAdd: the built-in server registers the deny-all default with TryAdd, so this wins whichever call runs first.
        services.Replace(ServiceDescriptor.Singleton<IMailboxAuthenticator>(sp => sp.GetRequiredService<IdentityMailboxAuthenticator>()));
        return services;
    }
}
