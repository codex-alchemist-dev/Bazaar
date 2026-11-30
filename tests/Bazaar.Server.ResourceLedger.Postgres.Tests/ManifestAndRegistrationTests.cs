using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ResourceLedger.Postgres.Tests;

/// <summary>The provider's manifest, its registration and the migration it carries.</summary>
public class ManifestAndRegistrationTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_that_depends_on_the_resource_ledger()
    {
        var m = ResourceLedgerPostgresComponent.ManifestDefinition;

        Assert.Equal("resource-ledger-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["resource-ledger"], m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.Tags!);
    }

    [Fact]
    public void The_provider_embeds_only_its_own_ttl_table_and_none_of_the_ledger_files()
    {
        var names = typeof(PostgresResourceLedger).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).ToArray();

        var only = Assert.Single(names);
        Assert.Contains("resource_ledger_postgres.0001_lease_ttl.sql", only, StringComparison.Ordinal);
    }

    [Fact]
    public void One_ledger_is_registered_as_both_the_ledger_and_its_admin_face()
    {
        using var data = NpgsqlDataSource.Create("Host=localhost");
        var services = new ServiceCollection().AddSingleton(data);
        services.AddBazaarResourceLedgerPostgres();

        using var provider = services.BuildServiceProvider();
        var ledger = provider.GetRequiredService<IResourceLedger>();

        Assert.IsType<PostgresResourceLedger>(ledger);
        Assert.Same(ledger, provider.GetRequiredService<IResourceLedgerAdmin>());
    }
}
