using Bazaar.Server.Company.Constitution;
using Bazaar.Server.Constitution.Postgres;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Setup.FirstRun.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Bazaar.Server.Constitution.Postgres.Tests;

/// <summary>
/// A cloned test database with the core schema (<c>common</c>), the <c>constitution</c> component SQL and the first-run SQL that owns
/// <c>constitution_acceptance</c> (the owner's acceptance of a commit, which the activation gate reads).
/// </summary>
public sealed class ConstitutionDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        // Windows without BAZAAR_TEST_PG has no database; each test skips itself.
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        await new MigrationRunner(DataSource, new BazaarMigrationOptions(16))
            .MigrateAsync(new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly), "linux", CancellationToken.None);

        await ApplyComponentSqlAsync(typeof(PgConstitutionAckStore).Assembly, ".components.constitution.");
        await ApplyComponentSqlAsync(typeof(PostgresAcceptedConstitutionSource).Assembly, ".components.setup_firstrun.");
    }

    private async Task ApplyComponentSqlAsync(System.Reflection.Assembly assembly, string marker)
    {
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.EndsWith(".sql", StringComparison.Ordinal) && n.Contains(marker, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        if (names.Count == 0)
            throw new InvalidOperationException($"No SQL matching '{marker}' is embedded in {assembly.GetName().Name}.");
        foreach (var name in names)
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await using var cmd = DataSource.CreateCommand(await reader.ReadToEndAsync());
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task AcceptAsync(string commit, Guid owner, DateTimeOffset acceptedAt)
    {
        await using var cmd = DataSource.CreateCommand(
            "INSERT INTO constitution_acceptance (commit_sha, accepted_by, accepted_at) VALUES ($1, $2, $3)");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = commit });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = owner });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = acceptedAt });
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<long> CountAckRowsAsync(Guid soulId)
    {
        await using var cmd = DataSource.CreateCommand("SELECT count(*) FROM constitution_ack WHERE soul_id = $1");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = soulId });
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}

/// <summary>The acknowledgement store, the accepted-commit source and the service over the real Postgres tables.</summary>
public sealed class PostgresConstitutionAckTests(ConstitutionDb db) : IClassFixture<ConstitutionDb>
{
    private const string _first = "1111111111111111111111111111111111111111";
    private const string _second = "2222222222222222222222222222222222222222";

    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-00000000000f");
    private static readonly Guid _ada = Guid.Parse("00000000-0000-7000-8000-00000000000a");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    [Fact]
    public async Task Recording_an_ack_is_true_the_first_time_and_false_on_a_repeat()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var store = new PgConstitutionAckStore(db.DataSource);
        var ack = new ConstitutionAck(_ada, 1, _first, _t0);

        var first = await store.RecordAsync(ack, ct);
        var repeat = await store.RecordAsync(ack with { AckedAt = _t0.AddMinutes(1) }, ct);

        Assert.True(first);
        Assert.False(repeat);
        Assert.Equal(1L, await db.CountAckRowsAsync(_ada));
    }

    [Fact]
    public async Task Latest_is_null_for_a_soul_that_never_acknowledged()
    {
        SkipWithoutDatabase();
        var store = new PgConstitutionAckStore(db.DataSource);

        Assert.Null(await store.GetLatestAsync(Guid.CreateVersion7(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Latest_returns_the_newest_acknowledgement_across_two_commits()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var store = new PgConstitutionAckStore(db.DataSource);
        var soul = Guid.CreateVersion7();
        await store.RecordAsync(new ConstitutionAck(soul, 1, _first, _t0), ct);
        await store.RecordAsync(new ConstitutionAck(soul, 2, _second, _t0.AddHours(1)), ct);

        var latest = await store.GetLatestAsync(soul, ct);

        Assert.NotNull(latest);
        Assert.Equal((2, _second, _t0.AddHours(1)), (latest.SoulVersion, latest.ConstitutionCommit, latest.AckedAt));
        Assert.Equal(soul, latest.SoulId);
    }

    [Fact]
    public async Task The_service_over_real_stores_gates_each_soul_on_the_commit_in_force()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider(_t0);
        var source = new PostgresAcceptedConstitutionSource(db.DataSource);
        var service = new ConstitutionAckService(source, new PgConstitutionAckStore(db.DataSource), clock);
        var soul = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        await db.AcceptAsync(_first, _owner, clock.GetUtcNow());
        Assert.Equal(ConstitutionAckOutcome.Recorded, await service.AcknowledgeAsync(soul, 1, _first, ct));

        var allowed = await service.CheckActivationAsync(soul, ct);
        Assert.Equal(new ConstitutionGateDecision(true, ConstitutionGateReason.None, _first), allowed);

        clock.Advance(TimeSpan.FromHours(1));
        await db.AcceptAsync(_second, _owner, clock.GetUtcNow());

        var outdated = await service.CheckActivationAsync(soul, ct);
        Assert.Equal(new ConstitutionGateDecision(false, ConstitutionGateReason.AcknowledgementOutdated, _second), outdated);
        Assert.Equal(ConstitutionGateReason.NotAcknowledged, (await service.CheckActivationAsync(other, ct)).Reason);

        Assert.Equal(ConstitutionAckOutcome.Recorded, await service.AcknowledgeAsync(soul, 1, _second, ct));

        var reallowed = await service.CheckActivationAsync(soul, ct);
        Assert.Equal(new ConstitutionGateDecision(true, ConstitutionGateReason.None, _second), reallowed);
    }
}

/// <summary>
/// The accepted-commit source over the real table. Its own class and so its own database: "no acceptance yet" is only true on a database
/// no other test has written an acceptance to, and the tests of one class share theirs in any order.
/// </summary>
public sealed class PostgresAcceptedConstitutionSourceTests(ConstitutionDb db) : IClassFixture<ConstitutionDb>
{
    private const string _first = "1111111111111111111111111111111111111111";
    private const string _second = "2222222222222222222222222222222222222222";

    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-00000000000f");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    [Fact]
    public async Task The_accepted_source_is_null_with_no_acceptance_and_the_newest_with_rows()
    {
        SkipWithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var source = new PostgresAcceptedConstitutionSource(db.DataSource);

        Assert.Null(await source.GetAcceptedCommitAsync(ct));

        await db.AcceptAsync(_first, _owner, _t0);
        await db.AcceptAsync(_second, _owner, _t0.AddDays(1));

        Assert.Equal(_second, await source.GetAcceptedCommitAsync(ct));
    }
}
