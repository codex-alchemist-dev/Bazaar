using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Bazaar.Server.Audit.Compliance.Postgres.Tests;

public sealed class AuditSummaryTests
{
    private const string _skip = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";
    private static readonly DateTimeOffset _t0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static Task<PgTestDatabase> CreateAsync(CancellationToken ct) => PgTestDatabase.CreateAsync(
        "auditcompliance",
        (ds, token) => new MigrationRunner(ds).MigrateAsync(
            new Ns(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly)), MigrateCommand.CurrentProvider(), token),
        ct);

    // Common 0004 creates audit_log; audit/0003 adds hash_format and on_behalf_of.
    private sealed class Ns(IMigrationSource inner) : IMigrationSource
    {
        public IReadOnlyList<string> Namespaces() => [BazaarMigrationNamespaces.Common, "audit"];

        public IReadOnlyList<MigrationFile> Load(string ns) => ns == BazaarMigrationNamespaces.Common
            ? [.. inner.Load(ns).Where(f => f.Version == 4)]
            : ns == "audit" ? [.. inner.Load(ns).Where(f => f.Version == 3)] : [];
    }

    private static async Task AppendAsync(NpgsqlDataSource ds, int minute, string kind, string payload, CancellationToken ct) =>
        await new PostgresAuditLog(ds).AppendAsync(new AuditEntry(_t0.AddMinutes(minute), "system:test", kind, payload), ct);

    [Fact]
    public async Task Counts_by_family_with_inclusive_from_and_exclusive_until_and_a_verified_chain()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        await AppendAsync(db.DataSource, 0, "erasure.proof", """{"n":0}""", ct);
        await AppendAsync(db.DataSource, 1, "erasure.hold", """{"n":1}""", ct);
        await AppendAsync(db.DataSource, 2, "approval.decided", """{"n":2}""", ct);
        await AppendAsync(db.DataSource, 3, "approval.requested", """{"n":3}""", ct);

        var source = new PostgresAuditSummarySource(db.DataSource);
        var s = await source.SummariseAsync(_t0.AddMinutes(1), _t0.AddMinutes(3), ct);

        Assert.Equal(2, s.Records);
        Assert.True(s.ChainVerified);
        Assert.Equal(1, s.CountsByKindFamily["erasure"]);
        Assert.Equal(1, s.CountsByKindFamily["approval"]);
        Assert.Equal(2, s.CountsByKindFamily.Count);

        var all = await source.SummariseAsync(_t0, _t0.AddMinutes(4), ct);
        Assert.Equal(4, all.Records);
        Assert.Equal(2, all.CountsByKindFamily["erasure"]);
        Assert.True(all.ChainVerified);
    }

    [Fact]
    public async Task Empty_range_has_zero_records_and_no_verdict()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        await AppendAsync(db.DataSource, 0, "a.b", "{}", ct);

        var s = await new PostgresAuditSummarySource(db.DataSource).SummariseAsync(_t0.AddDays(5), _t0.AddDays(6), ct);

        Assert.Equal(0, s.Records);
        Assert.Null(s.ChainVerified);
        Assert.Empty(s.CountsByKindFamily);
    }

    [Fact]
    public async Task A_span_wider_than_the_bound_is_not_checked()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        for (var i = 0; i < 3; i++)
            await AppendAsync(db.DataSource, i, "a.b", "{}", ct);

        var s = await new PostgresAuditSummarySource(db.DataSource, new AuditSummaryOptions(MaxVerifyRows: 2)).SummariseAsync(_t0, _t0.AddHours(1), ct);

        Assert.Equal(3, s.Records);
        Assert.Null(s.ChainVerified);
    }

    [Fact]
    public async Task A_tampered_row_in_range_fails_verification_and_a_tampered_row_before_it_does_not()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        for (var i = 0; i < 4; i++)
            await AppendAsync(db.DataSource, i, "a.b", $$"""{"n":{{i}}}""", ct);

        // The table refuses changes by trigger; a deliberate disable models an attacker with owner rights.
        await Exec(db.DataSource, "ALTER TABLE audit_log DISABLE TRIGGER USER", ct);
        await Exec(db.DataSource, """UPDATE audit_log SET payload = '{"n":99}' WHERE seq = 3""", ct);

        var source = new PostgresAuditSummarySource(db.DataSource);
        var bad = await source.SummariseAsync(_t0.AddMinutes(2), _t0.AddMinutes(4), ct);
        Assert.False(bad.ChainVerified);

        // A range that starts after the tampered row links to its stored hash, so it is judged on its own rows.
        var after = await source.SummariseAsync(_t0.AddMinutes(3), _t0.AddMinutes(4), ct);
        Assert.True(after.ChainVerified);
    }

    [Fact]
    public async Task The_summary_holds_no_payload_actor_or_hash()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await CreateAsync(ct);
        await AppendAsync(db.DataSource, 0, "erasure.proof", """{"secret":"alice@example.test"}""", ct);

        var s = await new PostgresAuditSummarySource(db.DataSource).SummariseAsync(_t0, _t0.AddHours(1), ct);

        var text = System.Text.Json.JsonSerializer.Serialize(s);
        Assert.DoesNotContain("alice", text);
        Assert.DoesNotContain("system:test", text);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public async Task A_reversed_range_is_refused()
    {
        var source = new PostgresAuditSummarySource(new NpgsqlDataSourceBuilder("Host=127.0.0.1;Port=1").Build());
        await Assert.ThrowsAsync<ArgumentException>(() => source.SummariseAsync(_t0.AddDays(1), _t0, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Component_registers_the_source_with_a_configured_bound()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Compliance:AuditSummary:MaxVerifyRows"] = "42" }).Build();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new AuditComplianceComponent().AddServices(services, config);

        Assert.Contains(services, d => d.ServiceType == typeof(Bazaar.Server.Compliance.IAuditSummarySource));
        Assert.Contains(services, d => d.ServiceType == typeof(AuditSummaryOptions) && ((AuditSummaryOptions)d.ImplementationInstance!).MaxVerifyRows == 42);
    }

    private static async Task Exec(NpgsqlDataSource ds, string sql, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
