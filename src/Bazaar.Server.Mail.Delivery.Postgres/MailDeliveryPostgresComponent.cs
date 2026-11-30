using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres;

/// <summary>
/// The Postgres provider of the mail delivery store (Provider). It owns no migrations: the tables it writes are the mail core's
/// (mail/0021 to mail/0025).
/// </summary>
public sealed class MailDeliveryPostgresComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-delivery-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["column-seal", "mail-delivery"],
        Provides: ["mail:delivery-store:postgres"],
        EnabledByDefault: false,
        Description: "Stores delivered inbound mail for the built-in mail server in Postgres, sealed through the column sealer.",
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

/// <summary>Composition point for the Postgres delivery store.</summary>
public static class MailDeliveryPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgMailDeliveryStore"/> as the <see cref="IMailDeliveryStore"/> (it seals through <see cref="IColumnSealer"/> when one is
    /// registered). Without an <see cref="NpgsqlDataSource"/> the store throws on use, so inbound mail waits at the sender instead of being lost.
    /// </summary>
    public static IServiceCollection AddBazaarMailDeliveryPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMailDeliveryStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgMailDeliveryStore(data, sp.GetService<IColumnSealer>())
            : new UnavailableMailDeliveryStore());
        services.TryAddSingleton<IOutboundMailStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgOutboundMailStore(data, sp.GetService<IColumnSealer>())
            : new UnavailableOutboundMailStore());
        // The owner re-queue port: metadata queries over the same tables. Without a data source every call fails, so the routes answer 503.
        services.TryAddSingleton<IMailRequeueStore>(sp => sp.GetService<NpgsqlDataSource>() is { } data
            ? new PgMailRequeueStore(data)
            : new UnavailableRequeueStore());
        return services;
    }

    /// <summary>The re-queue store when Postgres is not composed: every call fails.</summary>
    private sealed class UnavailableRequeueStore : IMailRequeueStore
    {
        private static InvalidOperationException Unavailable() => new("No Postgres data source is registered.");

        public Task<IReadOnlyList<ExhaustedHeldMail>> ListExhaustedHeldAsync(int maxAttempts, int limit, CancellationToken ct) => Task.FromException<IReadOnlyList<ExhaustedHeldMail>>(Unavailable());

        public Task<RequeueOutcome> RequeueHeldAsync(Guid messageId, int maxAttempts, CancellationToken ct) => Task.FromException<RequeueOutcome>(Unavailable());

        public Task<IReadOnlyList<FailedOutboundMail>> ListFailedOutboundAsync(int limit, CancellationToken ct) => Task.FromException<IReadOnlyList<FailedOutboundMail>>(Unavailable());

        public Task<RequeueOutcome> RequeueOutboundAsync(Guid messageId, DateTimeOffset now, CancellationToken ct) => Task.FromException<RequeueOutcome>(Unavailable());
    }

    /// <summary>The outbound store when Postgres is not composed: every call fails, so a submission answers "try later" and nothing is sent.</summary>
    private sealed class UnavailableOutboundMailStore : IOutboundMailStore
    {
        private static InvalidOperationException Unavailable() => new("No Postgres data source is registered.");

        public Task<QueuedOutbound?> EnqueueAsync(OutboundToStore mail, CancellationToken ct) => Task.FromException<QueuedOutbound?>(Unavailable());

        public Task<OutboundJob?> ClaimAsync(string key, DateTimeOffset now, TimeSpan lease, int maxAttempts, CancellationToken ct) => Task.FromException<OutboundJob?>(Unavailable());

        public Task<IReadOnlyList<string>> DueKeysAsync(DateTimeOffset now, int limit, CancellationToken ct) => Task.FromException<IReadOnlyList<string>>(Unavailable());

        public Task MarkSentAsync(string key, string backendMessageId, DateTimeOffset now, CancellationToken ct) => Task.FromException(Unavailable());

        public Task MarkRetryAsync(string key, DateTimeOffset nextAttemptAt, string reasonCode, bool refundAttempt, CancellationToken ct) => Task.FromException(Unavailable());

        public Task MarkFailedAsync(string key, string reasonCode, CancellationToken ct) => Task.FromException(Unavailable());

        public Task<int> FailExhaustedAsync(int maxAttempts, DateTimeOffset now, CancellationToken ct) => Task.FromException<int>(Unavailable());

        public Task<OutboundBacklog> CountAsync(CancellationToken ct) => Task.FromException<OutboundBacklog>(Unavailable());
    }

    /// <summary>The store when Postgres is not composed: every call fails, so the receiver answers "try later".</summary>
    private sealed class UnavailableMailDeliveryStore : IMailDeliveryStore
    {
        private static InvalidOperationException Unavailable() => new("No Postgres data source is registered.");

        public Task<DeliveryMailbox?> FindMailboxAsync(MailboxRef address, CancellationToken ct) => Task.FromException<DeliveryMailbox?>(Unavailable());

        public Task<StoredMail> StoreInboundAsync(InboundMailToStore mail, CancellationToken ct) => Task.FromException<StoredMail>(Unavailable());

        public Task SetStateAsync(Guid messageId, StoredMailState state, Guid? gcMessageId, CancellationToken ct) => Task.FromException(Unavailable());

        public Task<IReadOnlyList<HeldMail>> ListHeldAsync(HeldMailQuery query, CancellationToken ct) => Task.FromException<IReadOnlyList<HeldMail>>(Unavailable());

        public Task<byte[]?> ReadRawAsync(Guid messageId, CancellationToken ct) => Task.FromException<byte[]?>(Unavailable());

        public Task<int> RecordAttemptAsync(Guid messageId, DateTimeOffset at, CancellationToken ct) => Task.FromException<int>(Unavailable());

        public Task<HeldMailStats> HeldStatsAsync(int maxAttempts, CancellationToken ct) => Task.FromException<HeldMailStats>(Unavailable());
    }
}
