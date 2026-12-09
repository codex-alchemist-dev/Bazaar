using Bazaar.Server.CredentialBroker.Rotation;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.CredentialBroker.Postgres.Tests;

/// <summary>The durable staged-candidate log (<c>broker_rotation_candidate</c>), against a real PostgreSQL.</summary>
public sealed class RotationCandidateLogTests
{
    private const string _skipReason = "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.";

    private static PostgresRotationCandidateLog Log(NpgsqlDataSource dataSource, TimeProvider? time = null) => new(dataSource, time ?? TimeProvider.System, BrokerSeal.Shared);

    [Fact]
    public async Task A_staged_candidate_survives_a_new_log_instance_and_moves_through_its_states()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);

        await Log(db.DataSource).RecordAsync("secret-scope-key", "c1", RotationCandidateState.Staged, "dpapi", ct);

        // A restarted host reads the same row.
        var open = await Log(db.DataSource).ListOpenAsync("secret-scope-key", ct);
        var row = Assert.Single(open);
        Assert.Equal(("c1", RotationCandidateState.Staged, "dpapi"), (row.CandidateId, row.State, row.Detail));

        await Log(db.DataSource).RecordAsync("secret-scope-key", "c1", RotationCandidateState.Testing, "dpapi", ct);
        Assert.Equal(RotationCandidateState.Testing, Assert.Single(await Log(db.DataSource).ListOpenAsync("secret-scope-key", ct)).State);

        await Log(db.DataSource).RecordAsync("secret-scope-key", "c1", RotationCandidateState.Activated, "dpapi", ct);
        Assert.Empty(await Log(db.DataSource).ListOpenAsync("secret-scope-key", ct));
        var activated = await Log(db.DataSource).GetLatestActivatedAsync("secret-scope-key", ct);
        Assert.Equal("dpapi", activated?.Detail);
    }

    [Fact]
    public async Task Classes_are_separate_and_a_discarded_candidate_is_not_open_or_activated()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var log = Log(db.DataSource);

        await log.RecordAsync("secret-scope-key", "c1", RotationCandidateState.Staged, null, ct);
        await log.RecordAsync("github-app-key", "c1", RotationCandidateState.Staged, null, ct);
        await log.RecordAsync("github-app-key", "c1", RotationCandidateState.Discarded, null, ct);

        Assert.Single(await log.ListOpenAsync("secret-scope-key", ct));
        Assert.Empty(await log.ListOpenAsync("github-app-key", ct));
        Assert.Null(await log.GetLatestActivatedAsync("github-app-key", ct));
    }

    [Fact]
    public async Task A_reused_id_that_is_staged_again_after_it_ended_starts_a_new_life()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
        var log = Log(db.DataSource, time);

        await log.RecordAsync("github-app-key", "upload:agent-1", RotationCandidateState.Staged, "waiting for upload", ct);
        await log.RecordAsync("github-app-key", "upload:agent-1", RotationCandidateState.Activated, null, ct);
        time.Advance(TimeSpan.FromHours(5));
        await log.RecordAsync("github-app-key", "upload:agent-1", RotationCandidateState.Staged, "waiting for upload", ct);

        var row = Assert.Single(await log.ListOpenAsync("github-app-key", ct));
        Assert.Equal(time.GetUtcNow(), row.CreatedAt);
    }

    [Fact]
    public async Task The_table_refuses_an_unknown_state_and_a_long_detail()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, _skipReason);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await BrokerDatabase.CreateAsync(ct);

        await using var bad = db.DataSource.CreateCommand(
            "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, created_at, updated_at) VALUES ('c', 'i', 'weird', now(), now())");
        await Assert.ThrowsAsync<PostgresException>(() => bad.ExecuteNonQueryAsync(ct));
        await using var longDetail = db.DataSource.CreateCommand(
            "INSERT INTO broker_rotation_candidate (secret_class, candidate_id, state, detail, created_at, updated_at) VALUES ('c', 'i', 'staged', repeat('x', 201), now(), now())");
        await Assert.ThrowsAsync<PostgresException>(() => longDetail.ExecuteNonQueryAsync(ct));
    }

    [Fact]
    public void The_postgres_registration_binds_the_candidate_log_only_with_a_data_source()
    {
        var without = new ServiceCollection();
        without.AddBazaarCredentialBrokerPostgres();
        Assert.DoesNotContain(without, d => d.ServiceType == typeof(IRotationCandidateLog));

        var with = new ServiceCollection();
        with.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=none"));
        with.AddSingleton<Bazaar.Server.ColumnSeal.IColumnSealer>(BrokerSeal.NewSealer());
        with.AddBazaarCredentialBrokerPostgres();
        using var provider = with.BuildServiceProvider();
        Assert.IsType<PostgresRotationCandidateLog>(provider.GetRequiredService<IRotationCandidateLog>());
    }
}
