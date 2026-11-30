using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The Postgres provider of the built-in mail server's mailbox store (Provider). It owns no migrations: the tables it reads are the
/// mail core's (mail/0021).
/// </summary>
public sealed class MailBuiltInPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["mail:mailbox-store:postgres"],
        Description: "Stores built-in mail server mailboxes and messages in Postgres.",
        Tags: ["mail", "postgres"]);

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

/// <summary>Composition point for the Postgres mailbox store.</summary>
public static class MailBuiltInPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgMailboxStore"/> as the <see cref="IMailboxStore"/> when an <see cref="NpgsqlDataSource"/> is registered.
    /// Without one nothing is registered, and the built-in server reports that it has no mailbox store instead of guessing.
    /// </summary>
    public static IServiceCollection AddBazaarMailBuiltInPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailboxStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgMailboxStore(data)
            : new UnavailableMailboxStore());
        return services;
    }

    /// <summary>The store when Postgres is not composed: every answer is "unknown", so the listeners accept nothing.</summary>
    private sealed class UnavailableMailboxStore : IMailboxStore
    {
        public Task<BuiltInMailbox?> FindDeliverableAsync(string domain, string localPart, CancellationToken ct) =>
            Task.FromResult<BuiltInMailbox?>(null);

        public Task<bool> IsBazaarAddressAsync(string domain, string localPart, CancellationToken ct) =>
            Task.FromException<bool>(new InvalidOperationException("No Postgres data source is registered."));
    }
}
