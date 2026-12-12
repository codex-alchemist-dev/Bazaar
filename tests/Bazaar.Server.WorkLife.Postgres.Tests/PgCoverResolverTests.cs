using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Data.Migrations;
using Bazaar.Testing.Postgres;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres.Tests;

/// <summary>The cover resolver (docs/design/09, "Cover", WP6 [PROPOSED]) against the work_life schema, with the agent directory and availability faked.</summary>
public sealed class PgCoverResolverTests
{
    private static readonly Guid _a = Guid.Parse("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid _b = Guid.Parse("00000000-0000-7000-8000-00000000000b");
    private static readonly Guid _c = Guid.Parse("00000000-0000-7000-8000-00000000000c");

    private sealed class Agents(params (Guid Id, string Role, AgentState State)[] rows) : IAgentStore
    {
        public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([.. rows.Select(r => r.Id)]);
        public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult(rows.Where(r => r.Id == agentId).Select(r => new AgentRecord(r.Id, "n", null, r.State, DateTimeOffset.UnixEpoch)).Cast<AgentRecord?>().FirstOrDefault());
        public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) =>
            Task.FromResult(rows.Where(r => r.Id == agentId).Select(r => new AgentListing(r.Id, "n", r.Role)).Cast<AgentListing?>().FirstOrDefault());
        public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AgentListing>>([.. rows.Where(r => r.State != AgentState.Retired).Select(r => new AgentListing(r.Id, "n", r.Role))]);
    }

    private sealed class Availability(Dictionary<Guid, AgentWakeAvailability> answers) : IAgentAvailabilityReader
    {
        public ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult(answers.GetValueOrDefault(agentId, AgentWakeAvailability.Available));
    }

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("work_life", async (ds, token) =>
            await new MigrationRunner(ds).MigrateAsync(new EmbeddedMigrationSource(typeof(PgCoverResolver).Assembly), MigrateCommand.CurrentProvider(), token), ct);
    }

    private static async Task ScheduleAsync(NpgsqlDataSource db, Guid agent, Guid? cover, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("INSERT INTO agent_schedule (agent_id, tz, shifts, cover_agent_id) VALUES ($1, 'UTC', '[]'::jsonb, $2)");
        cmd.Parameters.AddWithValue(agent);
        cmd.Parameters.AddWithValue(cover is null ? DBNull.Value : cover);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    [Fact]
    public async Task The_assigned_cover_wins_unless_it_is_retired_or_on_vacation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await ScheduleAsync(db.DataSource, _a, _b, ct);
        var agents = new Agents((_a, "ops", AgentState.Active), (_b, "dev", AgentState.Active), (_c, "ops", AgentState.Active));

        var resolver = new PgCoverResolver(db.DataSource, agents, new Availability([]), agents, new CoverOptions { Assignment = "owner-chosen" });
        Assert.Equal(_b, await resolver.ResolveCoverAsync(_a, ct));

        var onVacation = new PgCoverResolver(db.DataSource, agents, new Availability(new() { [_b] = AgentWakeAvailability.Resting("on vacation") }), agents, new CoverOptions { Assignment = "owner-chosen" });
        Assert.Null(await onVacation.ResolveCoverAsync(_a, ct));

        var retired = new Agents((_a, "ops", AgentState.Active), (_b, "dev", AgentState.Retired));
        Assert.Null(await new PgCoverResolver(db.DataSource, retired, new Availability([]), retired, new CoverOptions { Assignment = "owner-chosen" }).ResolveCoverAsync(_a, ct));
    }

    [Fact]
    public async Task Auto_assignment_falls_back_to_a_peer_with_the_same_role_preferring_one_on_shift()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        await ScheduleAsync(db.DataSource, _a, null, ct);
        var agents = new Agents((_a, "ops", AgentState.Active), (_b, "ops", AgentState.Active), (_c, "ops", AgentState.Active), (Guid.Parse("00000000-0000-7000-8000-00000000000d"), "dev", AgentState.Active));

        // _b is off shift, _c is on shift: the one on shift wins although its id sorts later.
        var resolver = new PgCoverResolver(db.DataSource, agents, new Availability(new() { [_b] = AgentWakeAvailability.Resting("off shift") }), agents);
        Assert.Equal(_c, await resolver.ResolveCoverAsync(_a, ct));

        // Nobody on shift: the first peer by id.
        var allResting = new PgCoverResolver(db.DataSource, agents, new Availability(new() { [_b] = AgentWakeAvailability.Resting("off shift"), [_c] = AgentWakeAvailability.Resting("off shift") }), agents);
        Assert.Equal(_b, await allResting.ResolveCoverAsync(_a, ct));

        // Owner-chosen only: no assigned cover means none.
        Assert.Null(await new PgCoverResolver(db.DataSource, agents, new Availability([]), agents, new CoverOptions { Assignment = "owner-chosen" }).ResolveCoverAsync(_a, ct));
    }
}
