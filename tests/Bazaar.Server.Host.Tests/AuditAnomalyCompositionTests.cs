using Bazaar.Host.Endpoints;
using Bazaar.Server.AuditAnomaly;
using Bazaar.Server.AuditAnomaly.Postgres;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Cdax.Core;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The anomaly module in the host (docs/design/48-gap-decisions-security-identity.md section 5.6): installable, off by default, ordered after
/// the audit log, its migration is in the host source, and its Postgres store round-trips a containment (needs <c>BAZAAR_TEST_PG</c>).
/// </summary>
public sealed class AuditAnomalyCompositionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_modules_are_in_the_default_host_after_audit_and_off_by_default()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        var order = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();

        foreach (var id in new[] { "audit-anomaly", "audit-anomaly-postgres", "audit-anomaly-biometric", "audit-anomaly-http" })
        {
            Assert.Contains(id, order);
            Assert.False(manifests.Single(m => m.Id == id).EnabledByDefault);
        }

        Assert.True(order.IndexOf("audit") < order.IndexOf("audit-anomaly"));
        Assert.True(order.IndexOf("audit-anomaly") < order.IndexOf("audit-anomaly-postgres"));
        Assert.True(order.IndexOf("audit-anomaly") < order.IndexOf("audit-anomaly-biometric"));
    }

    [Fact]
    public void Switched_on_the_host_registers_the_undo_route_and_switched_off_it_does_not()
    {
        const string dbEnv = "BAZAAR_HOST_ANOMALY_TEST_DB";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        try
        {
            IServiceCollection Compose(bool on)
            {
                var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
                var settings = new Dictionary<string, string?>
                {
                    ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-anomaly-" + Guid.NewGuid().ToString("N")),
                    ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
                };
                foreach (var id in new[] { "audit-anomaly", "audit-anomaly-biometric", "audit-anomaly-http" })
                    settings["Cdax:Modules:" + id + ":Enabled"] = on ? "true" : "false";
                builder.Configuration.AddInMemoryCollection(settings);
                builder.Services.AddBazaarHostApplication(builder.Configuration);
                return builder.Services;
            }

            Assert.Contains(Compose(true), d => d.ServiceType == typeof(IModuleEndpoints) && d.ImplementationType?.Name == "AuditAnomalyHttpEndpoints");
            Assert.DoesNotContain(Compose(false), d => d.ServiceType == typeof(IModuleEndpoints) && d.ImplementationType?.Name == "AuditAnomalyHttpEndpoints");
        }
        finally
        {
            Environment.SetEnvironmentVariable(dbEnv, null);
        }
    }

    [Fact]
    public void The_containment_migration_is_in_the_host_source()
    {
        var source = HostMigrations.Source();

        Assert.Contains("audit_anomaly", source.Namespaces());
        Assert.Contains(source.Load("audit_anomaly"), f => f.Version == 1 && f.Name == "containment");
    }

    [Fact]
    public async Task The_postgres_store_keeps_a_containment_and_its_undone_state()
    {
        var pg = Environment.GetEnvironmentVariable("BAZAAR_TEST_PG");
        if (string.IsNullOrEmpty(pg))
        {
            Assert.Skip("BAZAAR_TEST_PG is not set.");
        }

        var database = "anomaly_" + Guid.NewGuid().ToString("N");
        await using (var admin = new NpgsqlDataSourceBuilder(pg).Build())
        {
            await using var create = admin.CreateCommand($"CREATE DATABASE {database}");
            await create.ExecuteNonQueryAsync(Ct);
        }

        var builder = new NpgsqlConnectionStringBuilder(pg) { Database = database };
        await using var data = NpgsqlDataSource.Create(builder.ConnectionString);
        await using (var connection = await data.OpenConnectionAsync(Ct))
        {
            foreach (var file in HostMigrations.Source().Load("audit_anomaly").OrderBy(f => f.Version))
            {
                await using var apply = new NpgsqlCommand(file.Sql, connection);
                await apply.ExecuteNonQueryAsync(Ct);
            }
        }

        var store = new PostgresContainmentStore(data);
        var now = DateTimeOffset.UtcNow;
        var record = new ContainmentRecord(Guid.NewGuid(), new ContainmentTarget(ContainmentScope.Agent, "agent-1"),
            ContainmentActions.BlockEgress | ContainmentActions.PauseSessions, "canary", "engine", now, now.AddMinutes(30), ContainmentState.InForce);

        await store.SaveAsync(record, Ct);
        var found = await store.FindAsync(record.Id, Ct);
        Assert.NotNull(found);
        Assert.Equal(record.Target, found.Target);
        Assert.Equal(record.Actions, found.Actions);
        Assert.Equal(ContainmentState.InForce, found.State);

        await store.SaveAsync(record with { State = ContainmentState.Undone }, Ct);
        Assert.Equal(ContainmentState.Undone, (await store.FindAsync(record.Id, Ct))!.State);
        Assert.Null(await store.FindAsync(Guid.NewGuid(), Ct));
    }
}
