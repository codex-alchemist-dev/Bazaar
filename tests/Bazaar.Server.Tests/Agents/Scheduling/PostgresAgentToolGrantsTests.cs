using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Tests.Security.Approvals.Db;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Agents.Scheduling;

/// <summary>Per-agent tool grants against a real PostgreSQL: an agent is granted only what was granted to it.</summary>
public sealed class PostgresAgentToolGrantsTests
{
    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _a = Guid.Parse("0196a6f0-0000-7000-8000-000000000a01");
    private static readonly Guid _b = Guid.Parse("0196a6f0-0000-7000-8000-000000000b01");

    [Fact]
    public async Task An_agent_with_no_grants_gets_no_tools()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var grants = new PostgresAgentToolGrants(db.DataSource);

        Assert.Empty(await grants.GrantedToolsAsync(_a, Ct));
    }

    [Fact]
    public async Task Grants_are_per_agent_ordered_and_revocable_without_erasing_history()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var grants = new PostgresAgentToolGrants(db.DataSource);

        await grants.GrantAsync(_a, "kanban.transition", "owner", Ct);
        await grants.GrantAsync(_a, "gc.post", "owner", Ct);
        await grants.GrantAsync(_b, "ryusei.list", "owner", Ct);

        Assert.Equal(["gc.post", "kanban.transition"], await grants.GrantedToolsAsync(_a, Ct));
        Assert.Equal(["ryusei.list"], await grants.GrantedToolsAsync(_b, Ct));

        await grants.RevokeAsync(_a, "gc.post", Ct);
        Assert.Equal(["kanban.transition"], await grants.GrantedToolsAsync(_a, Ct));

        await grants.GrantAsync(_a, "gc.post", "owner", Ct);
        Assert.Equal(["gc.post", "kanban.transition"], await grants.GrantedToolsAsync(_a, Ct));
    }

    [Fact]
    public async Task Defaults_go_only_to_agents_with_no_grant_row_and_never_undo_a_revoke()
    {
        SkipWithoutDatabase();
        await using var db = await ApprovalTestDb.CreateAsync(Ct);
        var grants = new PostgresAgentToolGrants(db.DataSource);
        foreach (var (id, state) in new[] { (_a, "active"), (_b, "active"), (_retired, "retired") })
        {
            await using var insert = db.DataSource.CreateCommand("INSERT INTO agent (agent_id, name, state) VALUES (@id, 'x', @state)");
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("state", state);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await grants.GrantAsync(_b, "kanban.transition", "owner", Ct);
        await grants.RevokeAsync(_b, "kanban.transition", Ct);

        var written = await grants.GrantDefaultsToUngrantedAsync(["ryusei.list", "github.pr_read"], "default-tool-grants", Ct);

        Assert.Equal(2, written);
        Assert.Equal(["github.pr_read", "ryusei.list"], await grants.GrantedToolsAsync(_a, Ct));
        Assert.Empty(await grants.GrantedToolsAsync(_b, Ct));
        Assert.Empty(await grants.GrantedToolsAsync(_retired, Ct));
        Assert.Equal(0, await grants.GrantDefaultsToUngrantedAsync(["ryusei.list"], "default-tool-grants", Ct));
    }

    private static readonly Guid _retired = Guid.Parse("0196a6f0-0000-7000-8000-000000000c01");
}
