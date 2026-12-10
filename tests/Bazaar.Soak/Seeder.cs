using Npgsql;

namespace Bazaar.Soak;

/// <summary>
/// Writes what no wire command creates yet (tests/Bazaar.EndToEnd.Tests/GAPS.md, gap 2): one agent and one group chat per lane, the grants the scripted calls need and an
/// all-day shift. Idempotent, so a second run on the same install finds the same rows.
/// </summary>
public static class Seeder
{
    public static async Task SeedAsync(NpgsqlDataSource db, int agents, Guid owner, CancellationToken ct)
    {
        await using var batch = db.CreateBatch();
        for (var i = 0; i < agents; i++)
        {
            var agent = Options.Agent(i);
            var gc = Options.Gc(i);
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', $2, $3) ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = gc }, new() { Value = "Soak lane " + i }, new() { Value = owner } } });
            foreach (var member in new[] { owner, agent })
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = gc }, new() { Value = member } } });
            }

            // Every agent is in the next lane's chat too, so the card it creates there can be handed to that agent (doc 12, Assign authority).
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = gc }, new() { Value = Options.Agent((i + 1) % agents) } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent (agent_id, name, state) VALUES ($1, $2, 'active') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = agent }, new() { Value = "Soak " + i } } });
            foreach (var tool in new[] { "kanban.create_task", "kanban.transition" })
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, $2, 'soak') ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = agent }, new() { Value = tool } } });
            }
        }

        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'soak') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = key }, new() { Value = System.Text.Json.JsonSerializer.Serialize(json) } } });
        }

        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES ($1, 'roadmap/phases/soak.md', 'Soak phase', 'plan', 'roadmap', '{\"kind\":\"phase\",\"status\":\"active\"}'::jsonb) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = Options.IntakeVaultId } } });
        await batch.ExecuteNonQueryAsync(ct);
    }
}
