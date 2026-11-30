using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Postgres;

/// <summary>
/// The Postgres provider of the mailbox credential store (Provider). It owns one table, <c>mail_builtin_credential</c>, in the
/// migration namespace <c>mail_builtin_identity</c>.
/// </summary>
public sealed class MailBuiltInIdentityPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin-identity-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["mail:credential-store:postgres"],
        Description: "Stores built-in mail server mailbox app credentials (hashes only) in Postgres.",
        Tags: ["mail", "identity", "postgres"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

/// <summary>Composition point for the Postgres mailbox credential store.</summary>
public static class MailBuiltInIdentityPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgMailboxCredentialStore"/> as the <see cref="IMailboxCredentialStore"/> when an <see cref="NpgsqlDataSource"/>
    /// is registered; without one the store is the
    /// Identity module's unavailable one (deny everything). Replaces the Identity module's default in either call order.
    /// </summary>
    public static IServiceCollection AddBazaarMailBuiltInIdentityPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IMailboxCredentialStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? (IMailboxCredentialStore)new PgMailboxCredentialStore(data)
            : new UnavailableMailboxCredentialStore()));
        return services;
    }
}
