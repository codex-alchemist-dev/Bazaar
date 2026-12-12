using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.ColumnSeal;
using Bazaar.Server.Vault;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Tests.Vault;

public class VaultComponentTests
{
    /// <summary>Stands in for the host's sealer so the Kanban stores resolve; the graph is built, never used.</summary>
    private sealed class UnusedSealer : IColumnSealer
    {
        public ValueTask<SealedColumnValue> SealAsync(ReadOnlyMemory<byte> plaintext, ColumnSealContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<byte[]> OpenAsync(SealedColumnValue sealedValue, ColumnSealContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class MarkerComponent(string id) : ICdaxModule
    {
        public ComponentManifest Manifest { get; } = new(id, "0.1.0", ComponentKind.Feature, [], []);

        public void AddServices(IServiceCollection services, IConfiguration configuration) =>
            services.AddSingleton(new Marker(id));
    }

    private sealed record Marker(string Id);

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void Vault_manifest_is_a_feature_with_no_dependencies_and_provides_the_vault_feature()
    {
        var manifest = new VaultComponent().Manifest;

        Assert.Equal("vault", manifest.Id);
        Assert.Equal("0.1.0", manifest.Version);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(["feature:vault"], manifest.Provides);
    }

    [Fact]
    public void Vault_manifest_id_and_provides_are_unique_among_the_host_components()
    {
        var ordered = ComponentGraph.Order([new KanbanComponent().Manifest, new VaultComponent().Manifest]);

        Assert.Equal(2, ordered.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, ordered.SelectMany(m => m.Provides).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Host_like_collection_with_vault_resolves_without_a_database_connection()
    {
        // NpgsqlDataSource.Create does not connect, so the graph can be built with no database running.
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<IColumnSealer>(new UnusedSealer());

        services.AddCdaxModules(Config(), [new KanbanComponent(), new VaultComponent()]);
        // The task store is the Postgres provider's, registered by the host next to the component (docs/design/04, neutral module plus provider).
        services.AddBazaarRyuseiFudaPostgres(Config());

        using var provider = services.BuildServiceProvider();
        Assert.Same(dataSource, provider.GetRequiredService<NpgsqlDataSource>());
        Assert.NotNull(provider.GetRequiredService<TaskService>());
    }

    [Fact]
    public async Task With_no_vault_configured_the_page_writer_resolves_and_refuses_only_when_it_writes()
    {
        // Before setup writes the default Vault there is no VaultWriter. An optional setup step (team roster) resolves the Talent Pool, which resolves the Souls charter
        // writer, which takes the page writer, at host start; resolving must not throw (doc 45 section 1.15a, doc 18).
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Git.IGitProvider>(new Bazaar.Server.Vault.Git.LibGit2GitProvider());
        services.AddCdaxModules(Config(), [new VaultComponent()]);
        using var provider = services.BuildServiceProvider();

        var writer = provider.GetRequiredService<Bazaar.Server.Vault.Writes.IVaultPageWriter>();

        Assert.NotNull(writer);
        Assert.Null(provider.GetService<Bazaar.Server.Vault.Writes.VaultWriter>());
        await Assert.ThrowsAnyAsync<Exception>(() => writer.CreateOrUpdatePageAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Enabled_vault_slot_is_invoked_by_the_kernel()
    {
        var services = new ServiceCollection();

        services.AddCdaxModules(Config(), [new MarkerComponent("vault")]);

        Assert.Single(services, d => d.ServiceType == typeof(Marker));
    }

    [Fact]
    public void Disabled_vault_component_is_not_registered()
    {
        var services = new ServiceCollection();

        services.AddCdaxModules(Config(("Cdax:Modules:vault:Enabled", "false")), [new MarkerComponent("vault")]);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(Marker));
    }

    [Fact]
    public void Vault_component_registers_the_read_side_search_services()
    {
        var services = new ServiceCollection();

        new VaultComponent().AddServices(services, Config());

        Assert.Contains(services, d => d.ServiceType == typeof(Bazaar.Server.Vault.Search.VaultSearchService));
        Assert.Contains(services, d => d.ServiceType == typeof(Bazaar.Server.Vault.Search.VaultSearchOptions));
    }

    [Fact]
    public void Vault_component_registers_the_offline_merge_engine_only_with_a_repo_configuration()
    {
        var bare = new ServiceCollection();
        new VaultComponent().AddServices(bare, Config());
        Assert.DoesNotContain(bare, d => d.ServiceType == typeof(Bazaar.Server.Vault.Writes.IVaultOfflineMergeEngine));

        var configured = new ServiceCollection();
        new VaultComponent().AddServices(
            configured,
            Config(("Memory:Vault:RepoPath", "/tmp/vault"), ("Memory:Vault:WriterName", "w"), ("Memory:Vault:WriterEmail", "w@example.test")));
        Assert.Contains(configured, d => d.ServiceType == typeof(Bazaar.Server.Vault.Writes.IVaultOfflineMergeEngine));
    }
}
