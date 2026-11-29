using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Security.Tests.Audit.Db;

public class AuditLogPostgresRegistrationTests
{
    [Fact]
    public void AddBazaarAuditLogPostgres_resolves_IAuditLog_as_the_Postgres_log_without_connecting()
    {
        // NpgsqlDataSource connects lazily, so resolving the log needs no database.
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=none;Username=none");
        using var provider = new ServiceCollection().AddBazaarAuditLogPostgres(dataSource).BuildServiceProvider();

        Assert.IsType<PostgresAuditLog>(provider.GetRequiredService<IAuditLog>());
    }

    [Fact]
    public void AddBazaarAuditLogPostgres_registers_one_singleton_so_every_resolver_shares_the_log()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=none;Username=none");
        using var provider = new ServiceCollection().AddBazaarAuditLogPostgres(dataSource).BuildServiceProvider();

        Assert.Same(provider.GetRequiredService<IAuditLog>(), provider.GetRequiredService<IAuditLog>());
    }

    [Fact]
    public void AddBazaarAuditLogPostgres_rejects_a_null_data_source()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddBazaarAuditLogPostgres(null!));
    }
}
