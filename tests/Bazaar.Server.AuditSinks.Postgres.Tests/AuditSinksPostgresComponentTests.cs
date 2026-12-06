using Bazaar.Server.AuditSinks.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.AuditSinks.Postgres.Tests;

public sealed class AuditSinksPostgresComponentTests
{
    private static readonly string[] _dependsOn = ["audit", "audit-sinks"];

    [Fact]
    public void Manifest_is_a_provider_whose_migration_namespace_is_auditsinks()
    {
        var manifest = new AuditSinksPostgresComponent().Manifest;

        Assert.Equal("auditsinks", manifest.Id);
        Assert.Equal("auditsinks", manifest.MigrationNamespace);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.Equal(_dependsOn, manifest.DependsOn);
        Assert.Contains("audit-sinks:provider:postgres", manifest.Provides);
    }

    [Fact]
    public void The_migration_folder_is_the_components_namespace()
    {
        var resources = typeof(AuditSinksPostgresComponent).Assembly.GetManifestResourceNames();

        Assert.Contains(resources, r => r.EndsWith(".Sql.components.auditsinks.0001_audit_sink_cursor.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void The_manifest_registers_only_its_health_contract_and_the_host_composes_the_store()
    {
        var services = new ServiceCollection();

        new AuditSinksPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());

        // The store itself is composed by the host (AddBazaarAuditSinksPostgres), so only the health contract is registered here.
        Assert.NotEmpty(services);
        Assert.All(services, d => Assert.Equal("IModuleHealth", d.ServiceType.Name));
    }

    [Fact]
    public void The_host_extension_registers_the_cursor_store_and_chain_reader_over_the_raw_data_source()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));

        services.AddBazaarAuditSinksPostgres();
        using var sp = services.BuildServiceProvider(validateScopes: true);

        Assert.IsType<PostgresAuditSinkCursorStore>(sp.GetRequiredService<IAuditSinkCursorStore>());
        Assert.IsType<PostgresAuditSinkSource>(sp.GetRequiredService<IAuditSinkSource>());
    }
}
