using Bazaar.Degradation;
using Bazaar.Server.Constellation;
using Bazaar.Server.Constellation.Memory.GitVault;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Hive;
using Bazaar.Server.Hive.Abstractions;
using Bazaar.Server.Hive.Postgres;
using Bazaar.Server.Hive.Settings;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Database;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

public sealed class HiveComponentTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static ServiceProvider Build(IConfiguration configuration, Action<IServiceCollection>? extra = null)
    {
        var services = new ServiceCollection();
        new HiveComponent().AddServices(services, configuration);
        extra?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class NullVault : IMemoryBatchSink, IHiveNoteReader
    {
        public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct) =>
            Task.FromResult(MemoryCommitResult.Success("sha"));

        public Task<string?> ReadAsync(string path, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public void Manifest_names_hive_with_soft_dependencies_on_memory_and_vault()
    {
        var manifest = HiveComponent.ManifestDefinition;

        Assert.Equal("hive", manifest.Id);
        Assert.Equal(ComponentKind.Feature, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(["constellation", "vault", "degradation"], manifest.Soft);
        Assert.Equal(HiveComponent.MigrationProvider, manifest.MigrationNamespace);
    }

    [Fact]
    public void Host_ships_the_hive_component_and_the_graph_accepts_its_soft_dependencies()
    {
        Assert.Contains(HostComponents.All, c => c.Manifest.Id == "hive");

        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        // Soft edges never fail the graph (BAZAAR-COMPONENTS.md section 4.1), whether or not "constellation" is shipped.
        Assert.Contains("hive", order);
    }

    [Fact]
    public void Host_migration_source_includes_the_hive_namespace()
    {
        var source = HostMigrations.Source();

        Assert.Contains("hive", source.Namespaces());
        Assert.Equal([1, 2], source.Load("hive").Select(f => f.Version).ToList());
    }

    [Fact]
    public async Task Without_a_data_source_the_stores_are_fail_closed_stand_ins_and_health_names_the_gap()
    {
        var reports = new RecordingParts();
        await using var provider = Build(Config(), s => s.AddSingleton<IDegradedParts>(reports));

        var grants = Assert.IsType<UnavailableHiveGrantStore>(provider.GetRequiredService<IHiveGrantStore>());
        var ledger = Assert.IsType<UnavailableHiveCopyLedger>(provider.GetRequiredService<IHiveCopyLedger>());
        Assert.Same(grants, provider.GetRequiredService<IHiveGrantStore>());
        Assert.IsType<HiveGrantPolicy>(provider.GetRequiredService<IHiveGrantPolicy>());
        Assert.Contains(reports.Seen, r => r.Module == "hive" && r.Part == "grant-store" && r.Missing.Any(m => m.Contains("NpgsqlDataSource")));
        Assert.Contains(reports.Seen, r => r.Module == "hive" && r.Part == "copy-ledger");

        // Nothing transfers, nothing is kept, and a write is refused rather than held in memory.
        var ct = TestContext.Current.CancellationToken;
        Assert.False(await grants.IsGrantedAsync("a", "b", HiveKind.Procedure, ct));
        Assert.Empty(await grants.ListAsync(ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => grants.AddAsync(new HiveGrant("a", "b", HiveKind.Procedure, "owner"), ct));
        Assert.Empty(await ledger.ListPendingAsync(ct));
        Assert.Empty(await ledger.ListCopiesAsync(ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => ledger.RecordCopyAsync(new HiveCopyRecord("p", new LessonRef("a", "x", HiveKind.Procedure), "b", false), ct));
    }

    [Fact]
    public async Task The_postgres_provider_without_a_data_source_registers_stand_ins_and_does_not_throw()
    {
        await using var provider = Build(Config(), s => s.AddBazaarHivePostgres());

        Assert.IsType<UnavailableHiveGrantStore>(provider.GetRequiredService<IHiveGrantStore>());
        Assert.IsType<UnavailableHiveCopyLedger>(provider.GetRequiredService<IHiveCopyLedger>());
    }

    private sealed class RecordingParts : IDegradedParts
    {
        public List<(string Module, string Part, IReadOnlyList<string> Missing)> Seen { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Seen.Add((moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => [.. Seen.Select(r => new DegradedPart(r.Module, r.Part, r.Missing))];
    }

    [Fact]
    public void With_a_data_source_the_postgres_stores_are_used()
    {
        // Creating a data source opens no connection, so a placeholder connection string is enough to check the wiring.
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused");
        using var provider = Build(Config(), s =>
        {
            s.AddSingleton(dataSource);
            s.AddBazaarHivePostgres();
        });

        Assert.IsType<PgHiveGrantStore>(provider.GetRequiredService<IHiveGrantStore>());
        Assert.IsType<PgHiveLedger>(provider.GetRequiredService<IHiveCopyLedger>());
    }

    [Fact]
    public void A_store_registered_earlier_is_kept()
    {
        var custom = new InMemoryHiveGrantStore();
        using var provider = Build(Config(), s => s.AddSingleton<IHiveGrantStore>(custom));

        // The component registered after it, so TryAdd leaves the custom store in place.
        Assert.Same(custom, provider.GetRequiredService<IHiveGrantStore>());
    }

    [Fact]
    public void Copy_service_resolves_once_memory_and_vault_services_exist()
    {
        var vault = new NullVault();
        using var provider = Build(Config(), s =>
        {
            s.AddSingleton<IMemoryBatchSink>(vault);
            s.AddSingleton<IHiveNoteReader>(vault);
        });

        Assert.NotNull(provider.GetRequiredService<HiveCopyService>());
    }

    [Fact]
    public void Copy_service_fails_with_a_clear_error_while_memory_and_vault_are_absent()
    {
        using var provider = Build(Config());

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<HiveCopyService>());

        Assert.Contains("IHiveNoteReader", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Batch_runs_nightly_by_default_and_the_interval_binds_from_the_hive_section()
    {
        using var defaults = Build(Config());
        Assert.Equal(TimeSpan.FromHours(24), defaults.GetRequiredService<HiveBatchOptions>().Interval);

        using var custom = Build(Config(("Bazaar:Hive:BatchInterval", "06:00:00")));
        Assert.Equal(TimeSpan.FromHours(6), custom.GetRequiredService<HiveBatchOptions>().Interval);
    }

    [Theory]
    [InlineData("00:00:30")]
    [InlineData("8.00:00:00")]
    [InlineData("often")]
    public void A_batch_interval_outside_the_range_fails_at_start(string value)
    {
        Assert.Throws<InvalidOperationException>(() => new HiveComponent().AddServices(new ServiceCollection(), Config(("Bazaar:Hive:BatchInterval", value))));
    }

    [Fact]
    public void The_batch_runner_resolves_once_the_copy_service_can_and_the_candidate_seam_is_empty()
    {
        var vault = new NullVault();
        using var provider = Build(Config(), s =>
        {
            s.AddSingleton<IMemoryBatchSink>(vault);
            s.AddSingleton<IHiveNoteReader>(vault);
        });

        Assert.NotNull(provider.GetRequiredService<HiveBatchRunner>());
        Assert.IsType<NoHiveCandidateSource>(provider.GetRequiredService<IHiveCandidateSource>());
    }

    [Fact]
    public void Options_default_to_the_protective_values()
    {
        using var provider = Build(Config());
        var options = provider.GetRequiredService<HiveCopyOptions>();

        Assert.Equal(30, options.ReviewDays);
        Assert.Equal(new HashSet<HiveKind> { HiveKind.Procedure, HiveKind.Failure }, options.AllowedKinds);
        Assert.Equal(MemoryTier.AgentVerified, options.MaxCopyTier);
    }

    [Fact]
    public void Options_bind_from_the_hive_section()
    {
        using var provider = Build(Config(
            ("Bazaar:Hive:ReviewDays", "0"),
            ("Bazaar:Hive:AllowedKinds:0", "failure"),
            ("Bazaar:Hive:AllowedKinds:1", "technical-fact"),
            ("Bazaar:Hive:WriterAgentId", "hive-writer"),
            ("Bazaar:Hive:MaxCopyTier", "UntrustedDerived")));
        var options = provider.GetRequiredService<HiveCopyOptions>();

        Assert.Equal(0, options.ReviewDays);
        Assert.Equal(new HashSet<HiveKind> { HiveKind.Failure, HiveKind.TechnicalFact }, options.AllowedKinds);
        Assert.Equal("hive-writer", options.WriterAgentId);
        Assert.Equal(MemoryTier.UntrustedDerived, options.MaxCopyTier);
    }

    [Theory]
    [InlineData("Bazaar:Hive:ReviewDays", "366")]
    [InlineData("Bazaar:Hive:ReviewDays", "-1")]
    [InlineData("Bazaar:Hive:ReviewDays", "soon")]
    [InlineData("Bazaar:Hive:AllowedKinds:0", "preference")]
    [InlineData("Bazaar:Hive:MaxCopyTier", "OwnerPromoted")]
    [InlineData("Bazaar:Hive:MaxCopyTier", "gold")]
    public void Options_that_would_loosen_a_limit_or_do_not_parse_fail_at_start(string key, string value)
    {
        Assert.Throws<InvalidOperationException>(() => new HiveComponent().AddServices(new ServiceCollection(), Config((key, value))));
    }

    [Fact]
    public void Host_components_resolve_the_copy_service_with_the_vault_backed_reader()
    {
        var repo = Path.Combine(Path.GetTempPath(), "bazaar-hive-host-" + Guid.NewGuid().ToString("N"));
        var configuration = Config(
            (ConstellationComponent.RepoPathKey, repo),
            (ConstellationComponent.WorktreeRootKey, repo + ".worktrees"),
            (ConstellationComponent.WriterNameKey, "Test Writer"),
            (ConstellationComponent.WriterEmailKey, "writer@example.invalid"),
            (ConstellationComponent.AuthorEmailFormatKey, "{agent}@example.invalid"));
        var services = new ServiceCollection();
        services.AddLogging();
        // The same component instances the host ships, in host order.
        foreach (var component in HostComponents.All.Where(c => c is ConstellationComponent or HiveComponent or Bazaar.Server.Vault.VaultComponent or Bazaar.Server.Vault.Git.VaultGitComponent))
        {
            component.AddServices(services, configuration);
        }

        using var provider = services.BuildServiceProvider();

        Assert.IsType<MemoryVaultHiveNoteReader>(provider.GetRequiredService<IHiveNoteReader>());
        Assert.NotNull(provider.GetRequiredService<HiveCopyService>());
    }

    [Fact]
    public void Hive_registers_its_two_setting_keys_with_the_registry_contributions()
    {
        using var provider = Build(Config());

        var names = provider.GetServices<ISettingContribution>().SelectMany(c => c.Settings).Select(s => s.Name).ToList();

        Assert.Equal(["hive.grants", "hive.allowed_kinds"], names);
    }

    [Fact]
    public void With_a_settings_store_the_grants_and_kinds_come_from_settings()
    {
        using var provider = Build(Config(), s => s.AddSingleton<ISettingStore>(new NoSettings()));

        Assert.IsType<SettingsHiveGrantStore>(provider.GetRequiredService<IHiveGrantStore>());
        Assert.IsType<SettingsHiveKindSource>(provider.GetRequiredService<IHiveKindSource>());
    }

    private sealed class NoSettings : ISettingStore
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, System.Text.Json.JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
