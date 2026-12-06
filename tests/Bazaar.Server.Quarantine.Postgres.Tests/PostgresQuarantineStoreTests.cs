using Bazaar.Server.Security.Quarantine;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Quarantine.Postgres.Tests;

public sealed class PostgresQuarantineStoreTests
{
    private static readonly QuarantineActor _owner = new("owner-1", QuarantineActorKind.Owner);
    private static readonly QuarantineActor _agent = new("agent-1", QuarantineActorKind.Agent);

    private static QuarantineRecord Record(string subjectId = "a1") =>
        new(Guid.NewGuid(), new QuarantineSubject(QuarantineSubjectKind.Agent, subjectId), QuarantineReason.AnomalyRule, _agent, null);

    [Fact]
    public void Manifest_is_a_provider_whose_migration_namespace_is_quarantine()
    {
        var manifest = new QuarantinePostgresComponent().Manifest;

        Assert.Equal("quarantine", manifest.Id);
        Assert.Equal("quarantine", manifest.MigrationNamespace);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.Contains("quarantine:provider:postgres", manifest.Provides);
        Assert.Contains(typeof(QuarantinePostgresComponent).Assembly.GetManifestResourceNames(),
            r => r.EndsWith(".Sql.components.quarantine.0001_quarantine_record.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void The_extension_registers_the_store_and_keeps_a_callers_own()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddBazaarQuarantinePostgres();
        using var sp = services.BuildServiceProvider();
        Assert.IsType<PostgresQuarantineStore>(sp.GetRequiredService<IQuarantineStore>());

        var own = new OwnStore();
        var other = new ServiceCollection();
        other.AddSingleton<IQuarantineStore>(own);
        other.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        other.AddBazaarQuarantinePostgres();
        using var sp2 = other.BuildServiceProvider();
        Assert.Same(own, sp2.GetRequiredService<IQuarantineStore>());
    }

    [Fact]
    public void The_manifest_registers_only_its_health_contract()
    {
        var services = new ServiceCollection();
        new QuarantinePostgresComponent().AddServices(services, new ConfigurationBuilder().Build());
        Assert.All(services, d => Assert.Equal("IModuleHealth", d.ServiceType.Name));
    }

    [Fact]
    public async Task Insert_get_and_second_active_insert_for_the_same_subject_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await QuarantineDatabase.CreateAsync(ct);
        var store = new PostgresQuarantineStore(db.DataSource);
        var first = Record();

        Assert.True(await store.TryInsertActiveAsync(first, ct));
        Assert.False(await store.TryInsertActiveAsync(Record(), ct));
        Assert.Equal(first, await store.GetAsync(first.Id, ct));
        Assert.Equal(first, await store.GetActiveAsync(first.Subject, ct));
        Assert.Null(await store.GetActiveAsync(new QuarantineSubject(QuarantineSubjectKind.Agent, "other"), ct));
    }

    [Fact]
    public async Task Release_is_once_only_keeps_the_row_and_frees_the_subject()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await QuarantineDatabase.CreateAsync(ct);
        var store = new PostgresQuarantineStore(db.DataSource);
        var record = Record();
        await store.TryInsertActiveAsync(record, ct);

        var released = await store.TryReleaseAsync(record.Id, _owner, ct);

        Assert.Equal(_owner, released!.ReleasedBy);
        Assert.Equal(QuarantineStatus.Released, released.Status);
        Assert.Null(await store.TryReleaseAsync(record.Id, _owner, ct));
        Assert.Null(await store.TryReleaseAsync(Guid.NewGuid(), _owner, ct));
        Assert.Null(await store.GetActiveAsync(record.Subject, ct));
        Assert.Equal(released, await store.GetAsync(record.Id, ct));
        Assert.True(await store.TryInsertActiveAsync(Record(), ct));
    }

    [Fact]
    public async Task Concurrent_inserts_for_one_subject_let_exactly_one_win()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await QuarantineDatabase.CreateAsync(ct);
        var store = new PostgresQuarantineStore(db.DataSource);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.TryInsertActiveAsync(Record("race"), ct)));

        Assert.Equal(1, results.Count(r => r));
    }

    private sealed class OwnStore : IQuarantineStore
    {
        public Task<QuarantineRecord?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<QuarantineRecord?>(null);

        public Task<QuarantineRecord?> GetActiveAsync(QuarantineSubject subject, CancellationToken ct = default) => Task.FromResult<QuarantineRecord?>(null);

        public Task<bool> TryInsertActiveAsync(QuarantineRecord record, CancellationToken ct = default) => Task.FromResult(true);

        public Task<QuarantineRecord?> TryReleaseAsync(Guid id, QuarantineActor releasedBy, CancellationToken ct = default) => Task.FromResult<QuarantineRecord?>(null);
    }
}
