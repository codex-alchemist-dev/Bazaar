using Npgsql;

namespace Bazaar.InstallProof;

/// <summary>
/// What a fresh install still has no path for, written here and named (tests/Bazaar.EndToEnd.Tests/GAPS.md): a group chat for the proof (no wire command creates a chat), the
/// engineer's membership in it (hire adds nobody to a chat), the golden image and VM row the process guest registers its channel for (hire creates no VM row on a host
/// without a hypervisor, doc 16), an all-day shift so the work-life rules do not hold the turn, and the engineer's state.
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

        // Doc 06 lifecycle (PROPOSED): Created, then Onboarding, then Active once the intro wake answers (hire onboarding). The scripted model is not up
        // while the roster is hired (the driver starts it in `run`), so the intro wake fails and the hires stay Onboarding; dispatch offers cards only to Active agents.
        // Named stand-in in GAPS.md: the proof sets the state.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET state = 'active', updated_at = now() WHERE agent_id = $1 AND state IN ('created', 'onboarding', 'resting')")
        { Parameters = { new() { Value = engineer } } });
        // Hire writes agent_schedule from the default shift (Mon-Fri 09-17 UTC, curfew 23-07), so a weekend or night run rests the engineer. The proof gives it an all-day schedule (named stand-in).
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent_schedule SET shifts = '[{\"days\":\"Mon,Tue,Wed,Thu,Fri,Sat,Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, curfew = NULL WHERE agent_id = $1")
        { Parameters = { new() { Value = engineer } } });
        await batch.ExecuteNonQueryAsync(ct);
    }
}
