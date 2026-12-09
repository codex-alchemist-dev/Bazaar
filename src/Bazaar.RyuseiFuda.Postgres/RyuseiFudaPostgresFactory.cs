using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.Security.Audit;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// Builds the RyuseiFuda services over Postgres without a container (tests and tools). The signatures follow the services'
/// former constructors, so a caller that held an <see cref="NpgsqlDataSource"/> reads the same.
/// </summary>
public static class RyuseiFudaPostgresFactory
{
    public static TaskService CreateTaskService(
        NpgsqlDataSource dataSource,
        IColumnSealer sealer,
        TaskServiceOptions? options = null,
        IGcLogWriter? gcLog = null,
        IGcExistence? gcExistence = null,
        IKanbanWaitSink? waitSink = null,
        Action<Exception>? onWaitSinkFailure = null,
        TimeProvider? time = null,
        IEnumerable<IKanbanChangeObserver>? changeObservers = null) =>
        new(new PgKanbanTaskStore(dataSource, sealer), options, gcLog, gcExistence, waitSink, onWaitSinkFailure, time, changeObservers);

    public static DeadlineScanHandler CreateDeadlineScanHandler(NpgsqlDataSource dataSource, IColumnSealer sealer, DeadlineScanOptions options) =>
        new(new PgKanbanDeadlineStore(dataSource, sealer), options);

    public static RyuseiTriggerService CreateTriggerService(
        NpgsqlDataSource dataSource,
        IColumnSealer sealer,
        ITransactionalAuditLog audit,
        RyuseiLimits? limits = null,
        IRyuseiObservatory? observatory = null) =>
        new(new PgRyuseiTriggerStore(dataSource, sealer, audit), audit, Fixed(limits), observatory);

    public static RyuseiTriggerListWireHandler CreateTriggerListWireHandler(NpgsqlDataSource dataSource, IColumnSealer sealer) =>
        new(new PgRyuseiTriggerStore(dataSource, sealer));

    public static RyuseiTickService CreateTickService(
        NpgsqlDataSource dataSource,
        IColumnSealer sealer,
        RyuseiLimits limits,
        TimeProvider time,
        Func<RyuseiTriggerRecord, TimeZoneInfo>? zoneOf = null,
        IGcLogWriter? gcLog = null,
        IGcEnsurer? gcCreate = null,
        ITransactionalAuditLog? audit = null,
        IPsychWardAdmission? ward = null,
        IRyuseiObservatory? observatory = null) =>
        new(new PgRyuseiTickStore(dataSource, sealer, audit), new FixedRyuseiLimitsSource(limits), time, zoneOf, gcLog, gcCreate, ward, observatory);

    public static RyuseiEventBridge CreateEventBridge(
        NpgsqlDataSource dataSource,
        IColumnSealer sealer,
        RyuseiLimits? limits = null,
        ITransactionalAuditLog? audit = null,
        IRyuseiObservatory? observatory = null,
        IPsychWardAdmission? ward = null) =>
        new(new PgRyuseiEventStore(dataSource, sealer, audit), Fixed(limits), observatory, ward);

    /// <summary>Wraps caps that never change. A null set means the shipped defaults, which the services apply themselves.</summary>
    private static FixedRyuseiLimitsSource? Fixed(RyuseiLimits? limits) =>
        limits is null ? null : new FixedRyuseiLimitsSource(limits);

    public static RyuseiEventListener CreateEventListener(
        NpgsqlDataSource dataSource,
        IColumnSealer sealer,
        RyuseiEventBridge bridge,
        IGcWakeSource gc,
        GcListenerOptions? options = null,
        TimeProvider? timeProvider = null,
        Microsoft.Extensions.Logging.ILogger<RyuseiEventListener>? logger = null) =>
        new(new PgRyuseiEventSource(dataSource, sealer), bridge, gc, options, timeProvider, logger);

    public static RoadmapSnapshotService CreateRoadmapSnapshotService(NpgsqlDataSource dataSource) =>
        new(new PgRoadmapStore(dataSource));
}
