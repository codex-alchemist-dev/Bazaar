using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One running Bazaar with the standing planning round switched on (docs/design/38, "Planning round" [PROPOSED]): the Ryusei schedule project and the
/// intake board are one project, the planner is the active agent whose role is <c>Architect</c> and the one participant role is <c>Engineer</c>.
/// Dispatch also serves the board, so a card the planner leaves unassigned is offered to the engineer. Two lanes: <c>planning-a</c> (planner) and <c>planning-b</c> (engineer).
/// </summary>
public class PlanningRoundFixture : EndToEndFixture
{
    public const string Objective = "roadmap/objectives/ship-notes.md";

    protected override IEnumerable<string> ExtraKeys() =>
    [
        $"--Bazaar:Ryusei:ProjectId={IntakeProjectId}",
        "--Bazaar:Planning:Enabled=true",
        "--Bazaar:Planning:PassInterval=00:00:01",
        "--Bazaar:Planning:PlannerRole=Architect",
        "--Bazaar:Planning:ParticipantRoles:0=Engineer",
        $"--Bazaar:Dispatch:ProjectIds:1={IntakeProjectId}",
        "--Bazaar:Dispatch:EligibleRoles:0=Engineer",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var planner = LaneOf("planning-a");
        var worker = LaneOf("planning-b");
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET role = 'Architect' WHERE agent_id = $1") { Parameters = { new() { Value = planner.AgentId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET role = 'Engineer' WHERE agent_id = $1") { Parameters = { new() { Value = worker.AgentId } } });
        // Stand-ins (GAPS.md): the tool grants a hire would write, and the roadmap documents.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.create_task', 'e2e-harness') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = planner.AgentId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'kanban.transition', 'e2e-harness') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = worker.AgentId } } });
        if (SeedsObjectiveRows)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("""
                INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES
                  ($1, 'roadmap/phases/p1.md', 'Phase one', 'plan', 'roadmap', '{"kind":"phase","status":"active"}'::jsonb),
                  ($1, 'roadmap/objectives/ship-notes.md', 'Ship the release notes', 'plan', 'roadmap', '{"kind":"objective","phase":"p1","status":"active","depends_on":[]}'::jsonb)
                ON CONFLICT DO NOTHING
                """)
            { Parameters = { new() { Value = IntakeVaultId } } });
        }

        await batch.ExecuteNonQueryAsync(ct);
        await SeedObjectiveAsync(db, ct);
    }

    /// <summary>True when the roadmap rows are inserted by hand (the stand-in of GAPS.md); a subclass that writes the objective for real turns it off.</summary>
    protected virtual bool SeedsObjectiveRows => true;

    /// <summary>Runs after the lanes are seeded; a subclass writes the roadmap objective here.</summary>
    protected virtual Task SeedObjectiveAsync(NpgsqlDataSource db, CancellationToken ct) => Task.CompletedTask;
}
