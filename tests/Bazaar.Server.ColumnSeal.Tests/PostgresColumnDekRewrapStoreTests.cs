using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Generations;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Tests;

/// <summary>
/// The re-wrap of <c>column_dek</c> from a retained KEK generation to the active one (doc 14 "Retired generation cleanup and the re-wrap pass"),
/// driven through the real generations job over a real file keyset and PostgreSQL. Skips when no PostgreSQL is available.
/// </summary>
public sealed class PostgresColumnDekRewrapStoreTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "colseal-rewrap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        await PgRoles.EnsureNoLoginRoleAsync(dataSource, "bazaar_app", ct);
        var assembly = typeof(PostgresColumnDekStore).Assembly;
        foreach (var name in new[] { "0001_column_dek", "0002_column_dek_rewrap_grant" })
        {
            var resource = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith(".Sql.column_seal." + name + ".sql", StringComparison.Ordinal));
            await using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            await using var cmd = dataSource.CreateCommand(await reader.ReadToEndAsync(ct));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<PgTestDatabase> CreateDbAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("colsealrw", MigrateAsync, Ct);
    }

    private static async Task RotateAsync(FileKekProvider provider)
    {
        var candidate = await provider.CreateCandidateGenerationAsync(Ct);
        await provider.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, Ct);
    }

    private static KekGenerationMaintenance Job(FileKekProvider provider, IKekRewrapStore store, RecordingAudit audit) =>
        new(provider, [store], [], audit, () => [], TimeProvider.System, KekGenerationOptions.Default);

    private static async Task<Dictionary<Guid, string>> KekIdsAsync(NpgsqlDataSource ds)
    {
        var map = new Dictionary<Guid, string>();
        await using var cmd = ds.CreateCommand("SELECT dek_id, kek_id FROM column_dek");
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
            map[reader.GetGuid(0)] = reader.GetString(1);
        return map;
    }

    /// <summary>Three scopes sealed under generation 1 (one of them retired), then two rotations: generation 3 is active.</summary>
    private async Task<(FileKekProvider Kek, List<(SealedColumnValue Value, ColumnSealContext Context, byte[] Plain)> Values)> SeedAsync(NpgsqlDataSource ds)
    {
        var kek = FileKekProvider.Open(Path.Combine(_root, "keys", "kek.bin"));
        var values = new List<(SealedColumnValue, ColumnSealContext, byte[])>();
        using (var store = new PostgresColumnDekStore(ds, kek))
        {
            var sealer = new ColumnSealer(store);
            foreach (var scope in new[] { "gc", "kanban", "ryusei" })
            {
                var plain = SealFixture.Random();
                var ctx = SealFixture.Context(scope: scope);
                values.Add((await sealer.SealAsync(plain, ctx, Ct), ctx, plain));
            }

            Assert.True(await store.RetireAsync(values[2].Item1.KeyId, Ct)); // a retired key still opens old values, so it is re-wrapped too
        }

        await RotateAsync(kek);
        await RotateAsync(kek);
        return (kek, values);
    }

    private static async Task AssertOpenAsync(NpgsqlDataSource ds, FileKekProvider kek, IEnumerable<(SealedColumnValue Value, ColumnSealContext Context, byte[] Plain)> values)
    {
        using var fresh = new PostgresColumnDekStore(ds, kek); // an empty cache: every key is read from the table and unwrapped
        var sealer = new ColumnSealer(fresh);
        foreach (var (value, ctx, plain) in values)
            Assert.Equal(plain, await sealer.OpenAsync(value, ctx, Ct));
    }

    [Fact]
    public async Task The_pass_moves_every_wrap_including_retired_keys_to_the_active_generation_and_values_still_open()
    {
        await using var db = await CreateDbAsync();
        var (kek, values) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var audit = new RecordingAudit();
        var active = kek.KekId;
        Assert.All((await KekIdsAsync(db.DataSource)).Values, id => Assert.NotEqual(active, id));

        var result = await Job(kek, new PostgresColumnDekRewrapStore(db.DataSource), audit).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, result.Status);
        Assert.Equal(3, result.Generations.Single(g => g.Generation == 1).Rewrapped);
        Assert.All(result.Generations, g => Assert.Equal(0, g.NotMoved));
        Assert.All((await KekIdsAsync(db.DataSource)).Values, id => Assert.Equal(active, id));
        await AssertOpenAsync(db.DataSource, kek, values);
        Assert.Contains(audit.Records, r => r.Kind == KekRewriter.StartedAuditKind);
        Assert.Contains(audit.Records, r => r.Kind == KekRewriter.CompletedAuditKind);
        Assert.Contains(audit.Records, r => r.Kind == "identity.kek.generation.rewrap");
    }

    [Fact]
    public async Task The_pass_resumes_after_a_simulated_crash_and_skips_rows_already_on_the_active_generation()
    {
        await using var db = await CreateDbAsync();
        var (kek, values) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var audit = new RecordingAudit();
        var real = new PostgresColumnDekRewrapStore(db.DataSource);
        var crashing = new CrashingStore(real, crashAfterReplaces: 1);

        var crashed = await Job(kek, crashing, audit).RewrapAsync(Ct);
        Assert.Equal(KekGenerationJobStatus.Blocked, crashed.Status);
        var mid = await KekIdsAsync(db.DataSource);
        Assert.Equal(1, mid.Values.Count(id => id == kek.KekId));
        await AssertOpenAsync(db.DataSource, kek, values); // every row opens under exactly one KEK, even mid-pass

        var replacesBefore = crashing.Replaces;
        crashing.CrashAfterReplaces = null;
        var resumed = await Job(kek, crashing, audit).RewrapAsync(Ct);

        Assert.Equal(KekGenerationJobStatus.Completed, resumed.Status);
        Assert.Equal(2, resumed.Generations.Single(g => g.Generation == 1).Rewrapped); // the row moved before the crash is not touched again
        Assert.Equal(replacesBefore + 2, crashing.Replaces);
        Assert.All((await KekIdsAsync(db.DataSource)).Values, id => Assert.Equal(kek.KekId, id));
        await AssertOpenAsync(db.DataSource, kek, values);

        var again = await Job(kek, crashing, audit).RewrapAsync(Ct);
        Assert.Equal(0, again.Generations.Sum(g => g.Rewrapped));
    }

    [Fact]
    public async Task A_row_under_another_generation_is_left_alone_by_a_pass_for_a_different_generation()
    {
        await using var db = await CreateDbAsync();
        var (kek, values) = await SeedAsync(db.DataSource);
        using var _ = kek;
        // A fourth key sealed while generation 3 was active... put it under generation 2 by hand: wrap with generation 2 as the active one.
        var second = kek.GetGeneration(2);
        var id = Guid.CreateVersion7();
        var plain = SealFixture.Random(32);
        var wrapped = await second.WrapAsync(plain, ColumnSealNames.BuildDekAad("odd", id), Ct);
        await using (var cmd = db.DataSource.CreateCommand("INSERT INTO column_dek (dek_id, scope, wrapped_dek, kek_id) VALUES ($1, 'odd', $2, $3)"))
        {
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(wrapped);
            cmd.Parameters.AddWithValue(second.KekId);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        var store = new PostgresColumnDekRewrapStore(db.DataSource);
        var report = await KekRewriter.RunAsync(kek.GetGeneration(1), kek, [store], new RecordingAudit(), ct: Ct);

        Assert.Equal(3, report.Rewrapped);
        Assert.Equal([id], report.Failed); // opens under neither generation 1 nor 3: reported, not touched
        Assert.Equal(second.KekId, (await KekIdsAsync(db.DataSource))[id]);
        await AssertOpenAsync(db.DataSource, kek, values);

        // The job's own loop visits generation 2 next and moves it.
        var result = await Job(kek, store, new RecordingAudit()).RewrapAsync(Ct);
        Assert.Equal(1, result.Generations.Single(g => g.Generation == 2).Rewrapped);
        Assert.Equal(kek.KekId, (await KekIdsAsync(db.DataSource))[id]);
    }

    [Fact]
    public async Task A_key_cached_before_the_pass_stays_valid_and_a_cache_miss_opens_the_new_wrap()
    {
        await using var db = await CreateDbAsync();
        var kek = FileKekProvider.Open(Path.Combine(_root, "keys", "kek.bin"));
        using var _ = kek;
        using var longLived = new PostgresColumnDekStore(db.DataSource, kek);
        var sealer = new ColumnSealer(longLived);
        var plain = SealFixture.Random();
        var ctx = SealFixture.Context();
        var value = await sealer.SealAsync(plain, ctx, Ct); // cached unwrapped in longLived
        await RotateAsync(kek);

        await Job(kek, new PostgresColumnDekRewrapStore(db.DataSource), new RecordingAudit()).RewrapAsync(Ct);

        Assert.Equal(plain, await sealer.OpenAsync(value, ctx, Ct)); // served from the cache: the DEK did not change
        await AssertOpenAsync(db.DataSource, kek, [(value, ctx, plain)]);
        // New keys are still created and opened under the active generation.
        var next = await sealer.SealAsync(plain, SealFixture.Context(scope: "other"), Ct);
        Assert.Equal(plain, await sealer.OpenAsync(next, SealFixture.Context(scope: "other"), Ct));
    }

    [Fact]
    public async Task A_wrap_changed_between_read_and_replace_is_a_conflict_and_nothing_is_written()
    {
        await using var db = await CreateDbAsync();
        var (kek, _) = await SeedAsync(db.DataSource);
        using var _ = kek;
        var store = new PostgresColumnDekRewrapStore(db.DataSource);
        var row = (await store.ListLiveWrapsAsync(null, 10, Ct))[0];

        var changed = await store.ReplaceWrapAsync(row.Id, new byte[] { 1, 2, 3 }, new byte[] { 4, 5, 6 }, "other", Ct);

        Assert.False(changed);
        Assert.NotEqual("other", (await KekIdsAsync(db.DataSource))[row.Id]);
    }

    private sealed class CrashingStore(IKekRewrapStore inner, int? crashAfterReplaces) : IKekRewrapStore
    {
        public int? CrashAfterReplaces { get; set; } = crashAfterReplaces;

        public int Replaces { get; private set; }

        public Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct) => inner.ListLiveWrapsAsync(afterId, limit, ct);

        public async Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
        {
            if (CrashAfterReplaces is { } limit && Replaces >= limit)
                throw new InvalidOperationException("simulated crash");
            var done = await inner.ReplaceWrapAsync(id, expected, replacement, kekId, ct);
            Replaces++;
            return done;
        }
    }

    private sealed class RecordingAudit : IKekAuditSink
    {
        public List<(string Kind, string Payload)> Records { get; } = [];

        public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
        {
            Records.Add((kind, payloadJson));
            return Task.CompletedTask;
        }
    }
}
