using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Portability.Personal.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Portability.Personal.Tests;

/// <summary>Only the core migrations the source reads: <c>common/0001</c> (gc tables) and <c>common/0008</c> (<c>person_key</c>).</summary>
internal sealed class PersonalSourceSubset(IMigrationSource inner) : IMigrationSource
{
    public IReadOnlyList<string> Namespaces() => ["common"];

    public IReadOnlyList<MigrationFile> Load(string ns) => [.. inner.Load(ns).Where(f => f.Version is 1 or 8)];
}

/// <summary>The source's SQL against the real <c>person_key</c> and <c>gc_message_version</c> tables. Skipped on Windows without a test PostgreSQL.</summary>
public sealed class PostgresPersonalFieldSourceTests
{
    private static readonly DateTimeOffset _destroyedAt = new(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PgTestDatabase> OpenAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync(
            "personal",
            async (ds, token) => await new MigrationRunner(ds, new BazaarMigrationOptions(16)).MigrateAsync(
                new PersonalSourceSubset(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)), MigrateCommand.CurrentProvider(), token),
            Ct);
    }

    private static async Task ExecAsync(NpgsqlDataSource ds, string sql, params object?[] args)
    {
        await using var cmd = ds.CreateCommand(sql);
        foreach (var a in args)
            cmd.Parameters.Add(new NpgsqlParameter { Value = a ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task AddKeyAsync(NpgsqlDataSource ds, Guid keyId, Guid person, bool destroyed) =>
        await ExecAsync(ds,
            "INSERT INTO person_key (key_id, person_id, wrapped_key, destroyed_at) VALUES ($1, $2, $3, $4)",
            keyId, person, destroyed ? null : new byte[] { 7, 7 }, destroyed ? _destroyedAt : null);

    private static async Task<Guid> AddGcAsync(NpgsqlDataSource ds)
    {
        var gc = Guid.CreateVersion7();
        await ExecAsync(ds, "INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'test', $1)", gc);
        return gc;
    }

    private static async Task AddVersionAsync(NpgsqlDataSource ds, Guid gc, Guid message, int version, long seq, Guid? key, bool tombstone = false)
    {
        if (version == 1)
            await ExecAsync(ds, "INSERT INTO gc_message (gc_id, message_id, first_seq, author_id) VALUES ($1, $2, $3, $1)", gc, message, seq);
        await ExecAsync(ds,
            "INSERT INTO gc_message_version (gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id, tombstone) VALUES ($1, $2, $3, $4, $5, $6, $7, $1, $8)",
            gc, message, version, seq,
            tombstone ? null : new byte[] { 1, 2, 3 }, tombstone ? null : new byte[] { 9, 9 }, tombstone ? null : key, tombstone);
    }

    [Fact]
    public async Task Subjects_list_live_and_erased_persons_and_envelopes_belong_to_the_persons_keys()
    {
        await using var db = await OpenAsync();
        var live = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        var erased = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
        var liveKey = Guid.CreateVersion7();
        await AddKeyAsync(db.DataSource, liveKey, live, destroyed: false);
        await AddKeyAsync(db.DataSource, Guid.CreateVersion7(), erased, destroyed: true);
        var gc = await AddGcAsync(db.DataSource);
        var m1 = Guid.CreateVersion7();
        var m2 = Guid.CreateVersion7();
        await AddVersionAsync(db.DataSource, gc, m1, 1, 1, liveKey);
        await AddVersionAsync(db.DataSource, gc, m1, 2, 2, null, tombstone: true);
        await AddVersionAsync(db.DataSource, gc, m2, 1, 3, Guid.CreateVersion7());
        var source = new PostgresPersonalFieldSource(db.DataSource);

        var subjects = await source.ListSubjectsAsync(Ct);
        var envelopes = await source.ReadEnvelopesAsync(PostgresPersonalFieldSource.SubjectId(live), Ct);

        Assert.Equal(2, subjects.Count);
        Assert.False(subjects.Single(s => s.SubjectId == live.ToString("N")).Erased);
        var gone = subjects.Single(s => s.SubjectId == erased.ToString("N"));
        Assert.True(gone.Erased);
        Assert.Equal(_destroyedAt, gone.ErasedAt);
        var e = Assert.Single(envelopes);
        Assert.Equal(liveKey.ToString("D"), e.KeyId);
        Assert.Equal($"gc.message_body.{gc:N}.{m1:N}.1", e.Field);
        Assert.Equal(new byte[] { 1, 2, 3 }, e.Ciphertext);
        Assert.Equal(new byte[] { 9, 9 }, e.Nonce);
    }

    [Fact]
    public async Task A_person_with_a_destroyed_and_a_live_key_is_not_erased()
    {
        await using var db = await OpenAsync();
        var person = Guid.CreateVersion7();
        await AddKeyAsync(db.DataSource, Guid.CreateVersion7(), person, destroyed: true);
        await AddKeyAsync(db.DataSource, Guid.CreateVersion7(), person, destroyed: false);

        var subjects = await new PostgresPersonalFieldSource(db.DataSource).ListSubjectsAsync(Ct);

        Assert.False(Assert.Single(subjects).Erased);
    }

    [Fact]
    public async Task The_source_writes_nothing()
    {
        await using var db = await OpenAsync();
        var person = Guid.CreateVersion7();
        await AddKeyAsync(db.DataSource, Guid.CreateVersion7(), person, destroyed: false);
        var source = new PostgresPersonalFieldSource(db.DataSource);

        await source.ListSubjectsAsync(Ct);
        await source.ReadEnvelopesAsync(PostgresPersonalFieldSource.SubjectId(person), Ct);

        await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM person_key");
        Assert.Equal(1L, await cmd.ExecuteScalarAsync(Ct));
    }
}
