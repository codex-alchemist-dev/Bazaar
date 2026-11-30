using Bazaar.Degradation;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Settings;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory.ReadLog;

/// <summary>
/// Registers the durable owner-read log (docs/design/constellation-memory-graph.md, "Owner-read access log"): the
/// <c>memory.read_log.*</c> settings, <see cref="IMemoryReadLog"/> and <see cref="IMemoryReadLogReader"/> over Postgres and the
/// hash-chained audit log. <c>MemoryGraphRetriever</c> picks up <see cref="IMemoryReadLog"/> when one is registered; without this call
/// nothing is logged. Resolved at first use: <see cref="NpgsqlDataSource"/> and <see cref="ITransactionalAuditLog"/> are required.
/// </summary>
public static class MemoryReadLogRegistration
{
    public static IServiceCollection AddMemoryReadLog(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, MemoryReadLogSettingContribution>());
        // The log is hash-chained through the transactional audit log (audit module, a soft dependency). Without it the log is not
        // built; IMemoryReadLog then refuses every record (fail closed: an owner read that cannot be logged is refused, never
        // run unlogged) and the reader answers an empty page.
        Type[] needs = [typeof(NpgsqlDataSource), typeof(ITransactionalAuditLog)];
        services.TryAddSingletonOrNull(
            "constellation-postgres",
            "memory-read-log",
            needs,
            sp =>
            {
                ISettingStore? store = sp.GetService<ISettingStore>();
                Func<CancellationToken, Task<int>>? maxIds = store is null
                    ? null
                    : ct => store.GetAsync(MemoryReadLogSettings.MaxIdsPerRowKey, cancellationToken: ct);
                return new PgMemoryReadLog(
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    sp.GetRequiredService<ITransactionalAuditLog>(),
                    sp.GetService<TimeProvider>(),
                    maxIds);
            });
        services.TryAddSingleton<IMemoryReadLog>(sp => sp.GetService<PgMemoryReadLog>() is { } log
            ? log
            : new UnavailableMemoryReadLog(sp.Missing("constellation-postgres", "memory-read-log", needs)));
        services.TryAddSingleton<IMemoryReadLogReader>(sp => sp.GetService<PgMemoryReadLog>() is { } log
            ? log
            : new UnavailableMemoryReadLog(sp.Missing("constellation-postgres", "memory-read-log", needs)));
        return services;
    }
}
