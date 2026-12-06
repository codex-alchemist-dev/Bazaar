using Bazaar.Server.ColumnSeal;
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
/// mail core's (mail/0021, quarantine mail/0022, IMAP columns mail/0023).
/// </summary>
public sealed class MailBuiltInPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-builtin-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["column-seal"],
        Provides: ["mail:mailbox-store:postgres"],
        Description: "Stores built-in mail server mailboxes and messages in Postgres and serves them to IMAP.",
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
    /// Registers <see cref="PgMailboxStore"/> as the <see cref="IMailboxStore"/> and <see cref="PgMailboxReadStore"/> as the
    /// <see cref="IMailboxReadStore"/> (it opens bodies through <see cref="IColumnSealer"/> when one is registered) when an <see cref="NpgsqlDataSource"/> is registered.
    /// Without one both stores answer "unknown" (no login can succeed, so the read side is never reached) instead of guessing.
    /// </summary>
    public static IServiceCollection AddBazaarMailBuiltInPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailboxStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgMailboxStore(data)
            : new UnavailableMailboxStore());
        services.TryAddSingleton<IMailboxReadStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgMailboxReadStore(data, sp.GetService<IColumnSealer>())
            : new UnavailableMailboxReadStore());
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

    /// <summary>The read store when Postgres is not composed. No login succeeds without the lookup store, so no session reaches it.</summary>
    private sealed class UnavailableMailboxReadStore : IMailboxReadStore
    {
        private static InvalidOperationException Unavailable() => new("No Postgres data source is registered.");

        public Task<MailFolderStatus> GetStatusAsync(Guid mailboxId, MailFolder folder, CancellationToken ct) => Task.FromException<MailFolderStatus>(Unavailable());

        public Task<IReadOnlyList<MailMessageSummary>> ListAsync(Guid mailboxId, MailFolder folder, int max, CancellationToken ct) =>
            Task.FromException<IReadOnlyList<MailMessageSummary>>(Unavailable());

        public Task<byte[]?> ReadAsync(Guid mailboxId, MailFolder folder, long uid, CancellationToken ct) => Task.FromException<byte[]?>(Unavailable());

        public Task<MailMarks?> UpdateFlagsAsync(Guid mailboxId, MailFolder folder, long uid, MailMarks add, MailMarks remove, CancellationToken ct) =>
            Task.FromException<MailMarks?>(Unavailable());

        public Task<IReadOnlyList<long>> ExpungeAsync(Guid mailboxId, MailFolder folder, CancellationToken ct) => Task.FromException<IReadOnlyList<long>>(Unavailable());
    }
}
