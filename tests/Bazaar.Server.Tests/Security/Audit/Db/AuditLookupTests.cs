using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Db;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Security.Audit.Db;

/// <summary>
/// <see cref="IAuditLogLookup"/> on <see cref="PostgresAuditLog"/> against a real PostgreSQL, with the migrated schema: the
/// sealed-storage anchor finds a scope's newest <c>seal.anchor.*</c> row through it (doc 61, doc 48 section 5.5a).
/// </summary>
public sealed class AuditLookupTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_newest_row_of_the_given_kinds_for_one_payload_value_is_found()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await AuditTestDb.CreateAsync(Ct);
        var log = new PostgresAuditLog(db.DataSource);
        string[] kinds = ["seal.anchor.publish", "seal.anchor.clear"];

        Assert.Null(await log.FindLatestAsync(kinds, "scope", "soul:1", Ct));

        await log.AppendAsync(new AuditEntry(_t0, "system:sealed-storage", "seal.anchor.publish", "{\"scope\":\"soul:1\",\"generation\":1,\"manifestHash\":\"aa\"}"), Ct);
        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(1), "system:sealed-storage", "seal.anchor.publish", "{\"scope\":\"soul:2\",\"generation\":9,\"manifestHash\":\"bb\"}"), Ct);
        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(2), "system:sealed-storage", "seal.anchor.publish", "{\"scope\":\"soul:1\",\"generation\":2,\"manifestHash\":\"cc\"}"), Ct);
        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(3), "agent:x", "tool.call", "{\"scope\":\"soul:1\"}"), Ct);

        var latest = await log.FindLatestAsync(kinds, "scope", "soul:1", Ct);
        Assert.Equal(3, latest!.Seq);
        Assert.Contains("\"generation\": 2", latest.Payload, StringComparison.Ordinal);

        await log.AppendAsync(new AuditEntry(_t0.AddSeconds(4), "system:sealed-storage", "seal.anchor.clear", "{\"scope\":\"soul:1\"}"), Ct);
        Assert.Equal("seal.anchor.clear", (await log.FindLatestAsync(kinds, "scope", "soul:1", Ct))!.Kind);
        Assert.Equal(2, (await log.FindLatestAsync(kinds, "scope", "soul:2", Ct))!.Seq);
        Assert.Null(await log.FindLatestAsync([], "scope", "soul:1", Ct));
        Assert.Null(await log.FindLatestAsync(kinds, "scope", "soul:3", Ct));
    }

    [Fact]
    public async Task The_migration_adds_the_partial_scope_index()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var db = await AuditTestDb.CreateAsync(Ct);

        await using var command = new NpgsqlCommand("SELECT indexdef FROM pg_indexes WHERE indexname = 'audit_log_seal_anchor_scope_idx'", await db.DataSource.OpenConnectionAsync(Ct));
        var definition = (string?)await command.ExecuteScalarAsync(Ct);

        Assert.NotNull(definition);
        Assert.Contains("seal.anchor.publish", definition, StringComparison.Ordinal);
    }
}
