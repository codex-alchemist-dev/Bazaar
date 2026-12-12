using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Wire.Connection;
using Bazaar.Server.Wire.Sync;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Glues the wire layer to the GC log (Stage 3 GLUE): the stream source, access policy and notification source over the log,
/// the body codec seam, the <c>subscribe</c>, <c>gc.send</c> and <c>gc.history</c> handlers, and the dispatcher's host service.
/// </summary>
/// <remarks>
/// Needs an <c>NpgsqlDataSource</c> registered, and <see cref="SubscriptionEngine"/> and <see cref="GcDispatcher"/> from
/// <c>AddBazaarSync</c>. Call it after <c>AddBazaarWire</c>. It registers the GC log itself (<c>AddGcLog</c>) unless the host
/// already did.
/// </remarks>
public static class GcWireServiceCollectionExtensions
{
    /// <summary>Registers the GC side of the wire. Safe to call once per host.</summary>
    public static IServiceCollection AddBazaarGcWire(this IServiceCollection services)
    {
        if (!services.Any(d => d.ServiceType == typeof(IGcLogWriter)))
            services.AddGcLog();

        services.TryAddSingleton<GcReadAccess>();
        services.TryAddSingleton<IGcReadAccess>(sp => sp.GetRequiredService<GcReadAccess>());
        services.TryAddSingleton<IGcWriteAccess>(sp => sp.GetRequiredService<GcReadAccess>());

        // Per-person AES-256-GCM bodies (docs/design/04 Question 2). The KEK provider is optional at registration: without one the
        // codec fails closed when it seals, so no body is stored in plaintext (see AesGcmGcBodyCodec).
        // Opened data keys are cached briefly and boundedly (Bazaar:Gc:KeyCacheTtlSeconds, default 15, 0 = off; Bazaar:Gc:KeyCacheMaxEntries,
        // default 1024). A shred in this process calls IDataKeyInvalidator; a shred elsewhere takes effect within the time to live.
        services.TryAddSingleton(sp => CreateKeyCache(sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>(), sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IDataKeyInvalidator>(sp => sp.GetRequiredService<PersonDataKeyCache>());
        services.TryAddSingleton<IGcBodyCodec>(sp => new AesGcmGcBodyCodec(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
            sp.GetService<Bazaar.Server.Identity.Kek.IKekProvider>(),
            sp.GetRequiredService<PersonDataKeyCache>()));

        // The operator's settings store. The settings component registers the registry and the audited store first; this fallback
        // only fills the store when the host did not register one.
        services.TryAddSingleton<Cdax.Settings.ISettingStore>(sp => new Bazaar.Server.Settings.Postgres.NpgsqlSettingStore(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
            sp.GetService<Cdax.Settings.ISettingAuditSink>() ?? new Cdax.Settings.InMemorySettingAuditSink(),
            sp.GetRequiredService<Cdax.Settings.SettingRegistry>(),
            sp.GetServices<Bazaar.Server.Settings.ISettingWriteGate>()));

        services.TryAddSingleton<Bazaar.Server.Gc.Mentions.IInboxRowWriter>(sp => new InboxRowWriter(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));

        // Wire 1.1 badge text (doc 02). The role and model come from the agent store; the cost comes from the message row's turn_id
        // priced by the Observatory (null when no Observatory is registered, so the cost fields stay null).
        services.TryAddSingleton<IGcMessageTurnSource>(sp => new PgGcMessageTurnSource(sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
        services.TryAddSingleton<IGcMessageCostSource>(sp => new ObservatoryGcMessageCostSource(
            sp.GetRequiredService<IGcMessageTurnSource>(), sp.GetService<Bazaar.Server.Observatory.IObservatoryService>()));
        services.TryAddSingleton<IGcAuthorBadgeSource>(sp => new AgentGcAuthorBadgeSource(sp.GetService<Bazaar.Server.Agents.Data.IAgentStore>(), sp.GetService<Npgsql.NpgsqlDataSource>()));
        // Wire 1.6 attachments on every read (doc 02). Without a column sealer the snapshots cannot be opened, so the reads carry none.
        services.TryAddSingleton<Bazaar.Server.Gc.Refs.IGcMessageRefSource>(sp => sp.GetService<Bazaar.Server.ColumnSeal.IColumnSealer>() is { } sealer
            ? new EntryRefStore(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sealer)
            : new NoGcMessageRefSource());
        services.TryAddSingleton<PgGcStreamSource>();
        services.TryAddSingleton<IGcStreamSource>(sp => sp.GetRequiredService<PgGcStreamSource>());
        services.TryAddSingleton<IGcHistorySource>(sp => sp.GetRequiredService<PgGcStreamSource>());
        services.TryAddSingleton<IGcMessageVersionSource>(sp => new PgGcMessageVersionSource(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<IGcBodyCodec>()));
        services.TryAddSingleton<Bazaar.Erasure.Abstractions.IErasureTombstoneWriter>(sp => new PgGcErasureTombstoneWriter(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Write.IGcLogWriter>(),
            sp.GetService<IDataKeyInvalidator>()));
        services.TryAddSingleton<IGcAgentContextReader>(sp => sp.GetRequiredService<PgGcStreamSource>());
        services.TryAddSingleton<IGcAccessPolicy>(sp => new GcStreamAccessPolicy(sp.GetRequiredService<IGcReadAccess>()));
        services.TryAddSingleton<IGcNotificationSource>(sp => new GcNotificationSource(sp.GetRequiredService<GcNotifyListener>()));

        services.AddSingleton<IWireRequestHandler, SubscribeHandler>();
        services.TryAddSingleton<PgGcEditSource>();
        services.TryAddSingleton<IGcEditSource>(sp => sp.GetRequiredService<PgGcEditSource>());
        services.AddSingleton<IWireRequestHandler, GcSendHandler>();
        services.AddSingleton<IWireRequestHandler, GcEditHandler>();
        services.TryAddSingleton<PgGcMembershipSource>();
        services.TryAddSingleton<Bazaar.Server.Gc.Members.IGcMembershipSource>(sp => sp.GetRequiredService<PgGcMembershipSource>());
        services.AddSingleton<IWireRequestHandler, GcMemberAddHandler>();
        services.AddSingleton<IWireRequestHandler, GcMemberRemoveHandler>();
        services.AddSingleton<IWireRequestHandler, GcArchiveHandler>();
        services.AddSingleton<IWireRequestHandler, GcUnarchiveHandler>();
        services.AddSingleton<IWireRequestHandler, GcHistoryHandler>();
        services.TryAddSingleton<Bazaar.Server.Gc.Members.IGcMemberListSource>(sp => new PgGcMemberListSource(
            sp.GetRequiredService<Npgsql.NpgsqlDataSource>()));
        services.AddSingleton<IWireRequestHandler, GcListHandler>();
        services.AddSingleton<IWireRequestHandler, GcMembersHandler>();
        return services;
    }

    private static PersonDataKeyCache CreateKeyCache(Microsoft.Extensions.Configuration.IConfiguration? configuration, TimeProvider? time)
    {
        var section = configuration?.GetSection("Bazaar:Gc");
        var ttl = double.TryParse(section?["KeyCacheTtlSeconds"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, PersonDataKeyCache.MaxTtl.TotalSeconds))
            : PersonDataKeyCache.DefaultTtl;
        var max = int.TryParse(section?["KeyCacheMaxEntries"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n
            : PersonDataKeyCache.DefaultMaxEntries;
        return new PersonDataKeyCache(ttl, max, time);
    }
}
