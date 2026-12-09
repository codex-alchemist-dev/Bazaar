using Bazaar.Server.Compliance.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Compliance.Postgres.Tests;

/// <summary>A database with the compliance migration (<c>Sql/compliance/0001_dsr_request.sql</c>), run as <c>bazaar_app</c>.</summary>
public sealed class DsrDb : PgFixture, IAsyncLifetime
{
    private NpgsqlDataSource? _app;

    /// <summary>Connections run as the runtime role, so a missing grant fails the test.</summary>
    public NpgsqlDataSource App => _app ?? throw new InvalidOperationException("DsrDb is not initialised.");

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        await PgRoles.EnsureNoLoginRoleAsync(DataSource, "bazaar_app");
        var assembly = typeof(PostgresDsrStore).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("compliance.0001_dsr_request.sql", StringComparison.Ordinal));
        await using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        await using var cmd = DataSource.CreateCommand(await reader.ReadToEndAsync());
        await cmd.ExecuteNonQueryAsync();

        // A pooled connection is normally reset when it returns to the pool, which drops SET ROLE; without the reset the role sticks.
        var builder = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(ConnectionString) { NoResetOnClose = true }.ConnectionString);
        builder.UsePhysicalConnectionInitializer(
            conn => { using var c = new NpgsqlCommand("SET ROLE bazaar_app", conn); c.ExecuteNonQuery(); },
            async conn => { await using var c = new NpgsqlCommand("SET ROLE bazaar_app", conn); await c.ExecuteNonQueryAsync(); });
        _app = builder.Build();
    }
}

/// <summary>The dsr_request store SQL on a real PostgreSQL, as the runtime role. Skipped without BAZAAR_TEST_PG or Docker.</summary>
public sealed class DsrStoreDbTests(DsrDb db) : IClassFixture<DsrDb>
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PostgresDsrStore Store() => new(db.App);

    private static DataSubjectRequest Request(DateTimeOffset received, DsrKind kind = DsrKind.Export) =>
        new(Guid.NewGuid(), Guid.NewGuid(), kind, received, received.AddDays(30), DsrStatus.Open, "human:owner");

    [Fact]
    public async Task A_request_round_trips_with_its_erasure_summary()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var open = Request(_now, DsrKind.Deletion);
        await Store().AddAsync(open, Ct);

        var queued = open with
        {
            Status = DsrStatus.InProgress,
            Outcome = "held_queued",
            Erasure = new DsrErasureSummary("HeldQueued", 0, 0, 0, false),
        };
        Assert.True(await Store().TryUpdateAsync(queued, DsrStatus.Open, Ct));

        var read = await Store().GetAsync(open.Id, Ct);
        Assert.Equal(queued, read);
        Assert.Null(await Store().GetAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Update_applies_only_when_the_stored_status_is_the_expected_one()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var open = Request(_now);
        await Store().AddAsync(open, Ct);
        var done = open with { Status = DsrStatus.Completed, ResultRef = "bundle-1", ClosedAt = _now.AddHours(1) };

        Assert.False(await Store().TryUpdateAsync(done, DsrStatus.InProgress, Ct));
        Assert.Equal(DsrStatus.Open, (await Store().GetAsync(open.Id, Ct))!.Status);
        Assert.True(await Store().TryUpdateAsync(done, DsrStatus.Open, Ct));
        Assert.False(await Store().TryUpdateAsync(done, DsrStatus.Open, Ct));
        Assert.Equal(done, await Store().GetAsync(open.Id, Ct));
    }

    [Fact]
    public async Task Lists_are_newest_first_filterable_by_status_and_range_lists_are_oldest_first()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using (var clear = db.DataSource.CreateCommand("DELETE FROM dsr_request"))
            await clear.ExecuteNonQueryAsync(Ct);
        var a = Request(_now.AddDays(-3));
        var b = Request(_now.AddDays(-2));
        var c = Request(_now.AddDays(-1));
        foreach (var r in new[] { a, b, c })
            await Store().AddAsync(r, Ct);
        await Store().TryUpdateAsync(b with { Status = DsrStatus.Refused, Outcome = "x", ClosedAt = _now }, DsrStatus.Open, Ct);

        Assert.Equal([c.Id, b.Id, a.Id], (await Store().ListAsync(null, 10, Ct)).Select(r => r.Id));
        Assert.Equal([b.Id], (await Store().ListAsync(DsrStatus.Refused, 10, Ct)).Select(r => r.Id));
        Assert.Equal([c.Id, b.Id], (await Store().ListAsync(null, 2, Ct)).Select(r => r.Id));
        Assert.Equal([a.Id, b.Id], (await Store().ListReceivedAsync(_now.AddDays(-3), _now.AddDays(-1), Ct)).Select(r => r.Id));
    }

    [Fact]
    public async Task Runtime_role_can_neither_delete_nor_update_the_identity_columns()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var open = Request(_now);
        await Store().AddAsync(open, Ct);

        await using (var who = db.App.CreateCommand("SELECT current_user"))
            Assert.Equal("bazaar_app", (string)(await who.ExecuteScalarAsync(Ct))!);

        await using var delete = db.App.CreateCommand("DELETE FROM dsr_request WHERE id = $1");
        delete.Parameters.AddWithValue(open.Id);
        await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync(Ct));

        await using var rewrite = db.App.CreateCommand("UPDATE dsr_request SET person_id = $2 WHERE id = $1");
        rewrite.Parameters.AddWithValue(open.Id);
        rewrite.Parameters.AddWithValue(Guid.NewGuid());
        await Assert.ThrowsAsync<PostgresException>(() => rewrite.ExecuteNonQueryAsync(Ct));
    }
}
