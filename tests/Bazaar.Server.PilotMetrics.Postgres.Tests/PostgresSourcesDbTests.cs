using Bazaar.Testing.Postgres;

namespace Bazaar.Server.PilotMetrics.Postgres.Tests;

/// <summary>
/// A database with the columns the pilot readers use, declared here in the shape of the owning migrations
/// (ryusei/0002 guard_event, common/0001 gc_event, common/0013 outcome_event, coding/0002 check_runs). The readers own no tables.
/// </summary>
public sealed class PilotDb : PgFixture, IAsyncLifetime
{
    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
        {
            return;
        }

        await base.InitializeAsync();
        await using var cmd = DataSource.CreateCommand("""
            CREATE TABLE guard_event (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), gc_id uuid, kind text NOT NULL, created_at timestamptz NOT NULL);
            CREATE TABLE gc_event (gc_id uuid NOT NULL, seq bigint NOT NULL, author_kind text NOT NULL, created_at timestamptz NOT NULL, PRIMARY KEY (gc_id, seq));
            CREATE TABLE outcome_event (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), kind text NOT NULL, pr_ref text NOT NULL, occurred_at timestamptz NOT NULL);
            CREATE TABLE check_runs (id uuid PRIMARY KEY DEFAULT gen_random_uuid(), flags text[] NOT NULL DEFAULT '{}', ran_at timestamptz NOT NULL);
            """);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>The readers on a real PostgreSQL. Skipped without BAZAAR_TEST_PG or Docker.</summary>
public sealed class PostgresSourcesDbTests(PilotDb db) : IClassFixture<PilotDb>
{
    private static readonly DateTimeOffset _from = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _until = _from.AddDays(7);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task ExecAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = db.DataSource.CreateCommand(sql);
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    [Fact]
    public async Task Guard_trips_count_trips_with_a_gc_inside_the_window_only()
    {
        SkipWithoutDatabase();
        await ExecAsync("DELETE FROM guard_event");
        var gc = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO guard_event (gc_id, kind, created_at) VALUES (@gc, 'pingpong', @in1), (@gc, 'depth', @in2), (NULL, 'trigger', @in1), (@gc, 'depth', @before), (@gc, 'depth', @until)",
            ("gc", gc), ("in1", _from.AddDays(1)), ("in2", _from.AddDays(3)), ("before", _from.AddSeconds(-1)), ("until", _until));

        var reading = await new PostgresGuardTripSource(db.DataSource).ReadAsync(_from, _until, Ct);

        Assert.Equal(new GuardTripFacts(2), reading.Value);
    }

    [Fact]
    public async Task Threads_are_distinct_gcs_with_owner_human_or_agent_events_in_the_window()
    {
        SkipWithoutDatabase();
        await ExecAsync("DELETE FROM gc_event");
        var (a, b, c, d) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecAsync(
            """
            INSERT INTO gc_event (gc_id, seq, author_kind, created_at) VALUES
              (@a, 1, 'agent', @in), (@a, 2, 'human', @in), (@b, 1, 'owner', @in), (@c, 1, 'system', @in), (@d, 1, 'agent', @before)
            """,
            ("a", a), ("b", b), ("c", c), ("d", d), ("in", _from.AddDays(2)), ("before", _from.AddDays(-2)));

        var reading = await new PostgresThreadActivitySource(db.DataSource).ReadAsync(_from, _until, Ct);

        Assert.Equal(new ThreadFacts(2), reading.Value);
    }

    [Fact]
    public async Task Outcomes_are_distinct_owner_accepted_prs_in_the_window()
    {
        SkipWithoutDatabase();
        await ExecAsync("DELETE FROM outcome_event");
        await ExecAsync(
            """
            INSERT INTO outcome_event (kind, pr_ref, occurred_at) VALUES
              ('owner_accept', 'r#1', @in), ('owner_accept', 'r#1', @in), ('owner_accept', 'r#2', @in), ('owner_reject', 'r#3', @in), ('owner_accept', 'r#4', @before)
            """,
            ("in", _from.AddDays(1)), ("before", _from.AddDays(-1)));

        var reading = await new PostgresOwnerAcceptOutcomeSource(db.DataSource).ReadAsync(_from, _until, Ct);

        Assert.Equal(new OutcomeFacts(2), reading.Value);
    }

    [Fact]
    public async Task Fake_success_counts_runs_with_a_fake_success_flag_but_not_other_flags()
    {
        SkipWithoutDatabase();
        await ExecAsync("DELETE FROM check_runs");
        await ExecAsync(
            """
            INSERT INTO check_runs (flags, ran_at) VALUES
              ('{}', @in), ('{skip-added}', @in), ('{test-removed,test-file-changed}', @in), ('{test-file-changed}', @in), ('{if-false-added}', @before)
            """,
            ("in", _from.AddDays(1)), ("before", _from.AddDays(-1)));

        var reading = await new PostgresFakeSuccessSource(db.DataSource).ReadAsync(_from, _until, Ct);

        Assert.Equal(new FakeSuccessFacts(4, 2), reading.Value);
    }

    [Fact]
    public async Task Empty_tables_give_zero_counts_not_unavailable()
    {
        SkipWithoutDatabase();
        await ExecAsync("DELETE FROM guard_event; DELETE FROM check_runs");

        var guards = await new PostgresGuardTripSource(db.DataSource).ReadAsync(_from, _until, Ct);
        var fake = await new PostgresFakeSuccessSource(db.DataSource).ReadAsync(_from, _until, Ct);

        Assert.Equal(new GuardTripFacts(0), guards.Value);
        Assert.Equal(new FakeSuccessFacts(0, 0), fake.Value);
    }

    [Fact]
    public async Task A_missing_table_is_unavailable_with_a_reason()
    {
        SkipWithoutDatabase();
        await ExecAsync("ALTER TABLE outcome_event RENAME TO outcome_event_gone");
        try
        {
            var reading = await new PostgresOwnerAcceptOutcomeSource(db.DataSource).ReadAsync(_from, _until, Ct);

            Assert.False(reading.IsAvailable);
            Assert.Contains("outcome_event", reading.UnavailableReason, StringComparison.Ordinal);
        }
        finally
        {
            await ExecAsync("ALTER TABLE outcome_event_gone RENAME TO outcome_event");
        }
    }
}
