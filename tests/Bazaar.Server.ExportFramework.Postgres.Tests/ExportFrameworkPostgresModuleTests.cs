using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ExportFramework.Postgres.Tests;

/// <summary>The manifest and the registration of the provider. No database is needed.</summary>
public sealed class ExportFrameworkPostgresModuleTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_that_depends_on_the_framework()
    {
        var manifest = ExportFrameworkPostgresComponent.ManifestDefinition;

        Assert.Equal("export-framework-postgres", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.True(manifest.EnabledByDefault);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(["export-framework"], manifest.SoftDependsOn);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.TagList);
    }

    [Fact]
    public void The_postgres_store_replaces_the_process_local_store_whichever_composed_first()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IExportRunStore, ProcessExportRunStore>();

        new ExportFrameworkPostgresComponent().AddServices(services, configuration);

        // The store is a factory: it resolves to the Postgres store when the host registered a data source (and to a degraded stand-in
        // that names the missing database when it did not), so the descriptor has a factory and no fixed implementation type.
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IExportRunStore));
        Assert.NotNull(descriptor.ImplementationFactory);

        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgresExportRunStore>(provider.GetRequiredService<IExportRunStore>());
    }

    [Fact]
    public void Files_round_trip_through_the_json_column_text_with_escaping()
    {
        var files = new[] { new ExportFileRef("a \"quoted\"/b.txt", "text/plain", 9, new string('d', 64)) };

        var json = PostgresExportRunStore.FilesJson(files);

        Assert.Equal(files, PostgresExportRunStore.ParseFiles(json));
    }

    [Fact]
    public void Timestamps_are_cut_to_the_microsecond_and_to_utc()
    {
        var value = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.FromHours(2)).AddTicks(7);

        var stored = PostgresExportRunStore.Micros(value);

        Assert.Equal(TimeSpan.Zero, stored.Offset);
        Assert.Equal(0, stored.Ticks % 10);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero), stored);
    }
}
