using Npgsql;

namespace Bazaar.InstallProof;

/// <summary>
/// What a fresh install still has no path for, written here and named (tests/Bazaar.EndToEnd.Tests/GAPS.md): a group chat for the proof (no wire command creates a chat), the
/// engineer's membership in it (hire adds nobody to a chat), the golden image and VM row the process guest registers its channel for (hire creates no VM row on a host
/// without a hypervisor, doc 16) and an all-day shift so the work-life rules do not hold the turn.
/// </summary>
public static class Seed
{
    public static readonly Guid ProofGc = new("50a40000-0000-4000-8000-0000000004c1");
    public static readonly Guid VmId = new("50a40000-0000-4000-8000-0000000004a1");
    public static readonly Guid ImageId = new("50a40000-0000-4000-8000-0000000004a2");

    public static async Task RunAsync(NpgsqlDataSource db, Guid owner, Guid engineer, CancellationToken ct)
    {
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc (gc_id, type_key, title, created_by) VALUES ($1, 'general', 'Proof room', $2) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = ProofGc }, new() { Value = owner } } });
        foreach (var member in new[] { owner, engineer })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) VALUES ($1, $2, 'member', 0) ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = ProofGc }, new() { Value = member } } });
        }

        // Hire adds nobody to a chat, so the hired Reviewer joins the proof chat here (a named stand-in); the review result is posted to the card's chat.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO gc_member (gc_id, principal_id, role, joined_seq) SELECT $1, agent_id, 'member', 0 FROM agent WHERE role = 'Reviewer' AND state = 'active' ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = ProofGc } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO golden_image (id, os, version, sha256, guest_agent_version, state) VALUES ($1, 'linux', 1, repeat('0', 64), '0.0.0', 'Ready') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = ImageId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO environment_vm (id, agent_id, os, parent_image_id, backend_ref, state, vcpu, memory_mb, disk_cap_gb) VALUES ($1, $2, 'linux', $3, 'process-guest-1', 'Running', 1, 512, 4) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = VmId }, new() { Value = engineer }, new() { Value = ImageId } } });
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'proof') ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = key }, new() { Value = System.Text.Json.JsonSerializer.Serialize(json) } } });
        }

        // The work-loop bundle holds no `review` (doc 17 Tier 1, a separate grant); the proof grants it to the engineer directly, as the end-to-end harness does for its tools.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES ($1, 'review', 'install-proof') ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = engineer } } });
        await batch.ExecuteNonQueryAsync(ct);
    }
}
