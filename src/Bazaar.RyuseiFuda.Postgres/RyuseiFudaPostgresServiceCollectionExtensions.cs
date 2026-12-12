using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>Registers the Postgres stores behind Kanban, the RyuseiFuda schedule and the roadmap.</summary>
public static class RyuseiFudaPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers (TryAdd) the stores the RyuseiFuda feature components need, plus the pieces that read the database directly: the
    /// assignment-wake context source and reply target, the board directory, and the wake chain-depth source. Needs an
    /// <c>NpgsqlDataSource</c> and an <see cref="ITransactionalAuditLog"/> in the container. When <c>Bazaar:Ryusei:ProjectId</c> is
    /// set it also registers the agent directory the tools use (doc 38, WP-R9).
    /// </summary>
    public static IServiceCollection AddBazaarRyuseiFudaPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Kanban (doc 12).
        services.TryAddSingleton<IKanbanTaskStore>(sp => new PgKanbanTaskStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<IKanbanDeadlineStore>(sp => new PgKanbanDeadlineStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<BoardDirectoryRepository>(sp => new BoardDirectoryRepository(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IBoardDirectoryReader>(sp => sp.GetRequiredService<BoardDirectoryRepository>());
        services.TryAddSingleton<IBoardDirectoryWriter>(sp => sp.GetRequiredService<BoardDirectoryRepository>());

        // Revive's resume ledger and Dispatch's offer exclusions (doc 12, "Resume of stalled In progress cards"). Replace, so the in-memory fallbacks a module may have added first lose.
        services.Replace(ServiceDescriptor.Singleton<IReviveLedger>(sp => new PgReviveLedger(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<ICardOfferExclusions>(sp => new PgCardOfferExclusions(sp.GetRequiredService<NpgsqlDataSource>())));

        // Kanban's part of the Constellation graph (doc 19): task and pr nodes, depends_on and implements edges.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConstellationGraphContributor, KanbanGraphContributor>());

        // The card a turn woken by an assignment shows the model (doc 12, Assignment wake). Without it that turn has no context.
        services.AddSingleton<IContextSource>(sp => new AssignmentContextSource(sp.GetRequiredService<NpgsqlDataSource>()));
        // The purpose of the trigger that woke a turn, marked untrusted (doc 38, PROPOSED; owner answer 2026-12-12).
        services.AddSingleton<IContextSource>(sp => new RyuseiPurposeContextSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<ITurnReplyTarget>(sp => new AssignmentReplyTarget(sp.GetRequiredService<NpgsqlDataSource>()));

        // RyuseiFuda schedule (doc 38, Layer 2).
        services.TryAddSingleton<IRyuseiTriggerStore>(sp => new PgRyuseiTriggerStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer)),
            sp.GetRequiredService<ITransactionalAuditLog>()));
        services.TryAddSingleton<IRyuseiTickStore>(sp => new PgRyuseiTickStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer)),
            sp.GetService<ITransactionalAuditLog>()));
        services.TryAddSingleton<IRyuseiEventStore>(sp => new PgRyuseiEventStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer)),
            sp.GetService<ITransactionalAuditLog>()));
        services.TryAddSingleton<IRyuseiEventSource>(sp => new PgRyuseiEventSource(
            sp.GetRequiredService<NpgsqlDataSource>(),
            (Bazaar.Server.ColumnSeal.IColumnSealer)sp.GetRequiredService(typeof(Bazaar.Server.ColumnSeal.IColumnSealer))));
        services.TryAddSingleton<IRyuseiWakeDepthSource>(sp => new RyuseiWakeDepthSource(sp.GetRequiredService<NpgsqlDataSource>()));

        // The tools need the project the directory is built for, and no table links an agent to a project yet, so the directory exists
        // only when the operator sets Bazaar:Ryusei:ProjectId (see SqlRyuseiAgentDirectory).
        if (Guid.TryParse(configuration[$"{RyuseiScheduleComponent.SectionName}:ProjectId"], out var projectId))
        {
            services.TryAddSingleton<IRyuseiAgentDirectory>(sp => new SqlRyuseiAgentDirectory(sp.GetRequiredService<NpgsqlDataSource>(), projectId));
        }

        // Roadmap (doc 38, Layer 3).
        services.TryAddSingleton<IRoadmapStore>(sp => new PgRoadmapStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}
