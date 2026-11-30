using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.AuditView.Postgres.Tests;

public sealed class AuditViewPostgresComponentTests
{
    private static readonly string[] _dependsOn = ["audit", "audit-view"];

    [Fact]
    public void Manifest_is_a_provider_on_the_audit_log_and_the_viewer()
    {
        var manifest = new AuditViewPostgresComponent().Manifest;

        Assert.Equal("audit-view-postgres", manifest.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, manifest.Kind);
        Assert.Equal(_dependsOn, manifest.DependsOn);
        Assert.Contains("audit-view:provider:postgres", manifest.Provides);
    }

    [Fact]
    public void The_manifest_registers_only_its_health_contract_and_the_host_composes_the_read_port()
    {
        var services = new ServiceCollection();

        new AuditViewPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());

        // The read port itself is composed by the host (AddBazaarAuditViewPostgres), so only the health contract is registered here.
        Assert.NotEmpty(services);
        Assert.All(services, d => Assert.Equal("IModuleHealth", d.ServiceType.Name));
    }

    [Fact]
    public void The_host_extension_registers_the_postgres_read_port_over_the_raw_data_source()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));

        services.AddBazaarAuditViewPostgres();
        using var sp = services.BuildServiceProvider(validateScopes: true);

        Assert.IsType<PostgresAuditViewSource>(sp.GetRequiredService<IAuditViewSource>());
    }

    [Fact]
    public void A_caller_registered_source_wins()
    {
        var own = new NeverSource();
        var services = new ServiceCollection();
        services.AddSingleton<IAuditViewSource>(own);
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));

        services.AddBazaarAuditViewPostgres();
        using var sp = services.BuildServiceProvider(validateScopes: true);

        Assert.Same(own, sp.GetRequiredService<IAuditViewSource>());
    }

    private sealed class NeverSource : IAuditViewSource
    {
        public Task<IReadOnlyList<AuditSourceRow>> ReadAsync(AuditSourceQuery query, CancellationToken ct = default) =>
            throw new InvalidOperationException("Not used by this test.");
    }
}
