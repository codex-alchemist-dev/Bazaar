using System.Text.Json;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.AuditView.Postgres.Tests;

public sealed class PostgresAuditViewSourceTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly long[] _firstThree = [1, 2, 3];
    private static readonly long[] _lastTwo = [4, 5];
    private static readonly long[] _firstFour = [1, 2, 3, 4];

    private static byte[] Hash(byte b) => Enumerable.Repeat(b, 32).ToArray();

    private static async Task SeedAsync(NpgsqlDataSource ds, long count, CancellationToken ct)
    {
        for (long seq = 1; seq <= count; seq++)
        {
            await using var cmd = ds.CreateCommand(
                "INSERT INTO audit_log (seq, ts, actor, kind, payload, prev_hash, hash) VALUES ($1, $2, 'system:test', 'test.kind', CAST($3 AS jsonb), $4, $5)");
            cmd.Parameters.AddWithValue(seq);
            cmd.Parameters.AddWithValue(_at);
            cmd.Parameters.AddWithValue("{\"n\":" + seq + "}");
            cmd.Parameters.AddWithValue(Hash((byte)(seq - 1)));
            cmd.Parameters.AddWithValue(Hash((byte)seq));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    [Fact]
    public async Task Pages_follow_the_sequence_and_the_limit()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, AuditViewDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await AuditViewDatabase.CreateAsync(ct);
        await SeedAsync(db.DataSource, 5, ct);
        var source = new PostgresAuditViewSource(db.DataSource);

        var first = await source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: null, From: null, To: null, Limit: 3), ct);
        var rest = await source.ReadAsync(new AuditSourceQuery(AfterSeq: 3, ToSeq: null, From: null, To: null, Limit: 10), ct);

        Assert.Equal(_firstThree, first.Select(r => r.Seq));
        Assert.Equal(_lastTwo, rest.Select(r => r.Seq));
    }

    [Fact]
    public async Task Sequence_and_time_windows_bound_the_read()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, AuditViewDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await AuditViewDatabase.CreateAsync(ct);
        await SeedAsync(db.DataSource, 5, ct);
        var source = new PostgresAuditViewSource(db.DataSource);

        var toSeq = await source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: 4, From: null, To: null, Limit: 10), ct);
        var inWindow = await source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: null, From: _at.AddMinutes(-1), To: _at.AddMinutes(1), Limit: 10), ct);
        var beforeWindow = await source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: null, From: null, To: _at.AddDays(-1), Limit: 10), ct);

        Assert.Equal(_firstFour, toSeq.Select(r => r.Seq));
        Assert.Equal(5, inWindow.Count);
        Assert.Empty(beforeWindow);
    }

    [Fact]
    public async Task The_payload_comes_back_as_stored_text_and_the_row_keeps_its_fields()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, AuditViewDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await AuditViewDatabase.CreateAsync(ct);
        await SeedAsync(db.DataSource, 1, ct);
        var source = new PostgresAuditViewSource(db.DataSource);

        var row = Assert.Single(await source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: null, From: null, To: null, Limit: 1), ct));

        Assert.Equal(1, row.Seq);
        Assert.Equal("system:test", row.Actor);
        Assert.Equal("test.kind", row.Kind);
        Assert.Equal(1, JsonElement.Parse(row.Payload).GetProperty("n").GetInt64());
    }

    [Fact]
    public async Task A_non_positive_limit_is_refused_before_the_database_is_touched()
    {
        using var ds = NpgsqlDataSource.Create("Host=localhost");
        var source = new PostgresAuditViewSource(ds);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            source.ReadAsync(new AuditSourceQuery(AfterSeq: 0, ToSeq: null, From: null, To: null, Limit: 0), TestContext.Current.CancellationToken));
    }
}
