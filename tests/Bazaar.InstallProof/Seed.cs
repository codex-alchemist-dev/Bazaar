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

        // The agent's repository lease (doc 14: a token is narrowed to the repositories of one lease; doc 17 names it github:repo:<name>). The Passport credential row it hangs on has no
        // creating path for an App key yet (the key itself is imported with `github-app import`), so the proof writes the row and a standing lease. Named stand-in.
        await using var existing = db.CreateCommand("SELECT count(*) FROM credential_lease WHERE agent_id = $1 AND scope = 'github:repo:sample'");
        existing.Parameters.AddWithValue(engineer);
        var haveLease = (long)(await existing.ExecuteScalarAsync(ct))! > 0; // a resumed run (--skip-install) seeds once
        var dek = Guid.CreateVersion7();
        var credential = Guid.CreateVersion7();
        if (!haveLease)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO soul_dek (dek_id, scope, wrapped_dek, kek_id) VALUES ($1, 'proof-github-app', '\\x00'::bytea, 'proof')")
            { Parameters = { new() { Value = dek } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO credential (credential_id, service, kind, handle, ciphertext, nonce, dek_id, tier, status) VALUES ($1, 'github', 'app_key', 'github-app', '\\x00'::bytea, '\\x000000000000000000000000'::bytea, $2, 'ordinary', 'active')")
            { Parameters = { new() { Value = credential }, new() { Value = dek } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO credential_lease (lease_id, agent_id, credential_id, scope, expires_at) VALUES ($1, $2, $3, 'github:repo:sample', now() + interval '12 hours')")
            { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = engineer }, new() { Value = credential } } });
        }

        // Doc 06 lifecycle (PROPOSED): Created, then Onboarding, then Active once the checklist passes. Nothing runs that sequence for a hired agent yet (only the first-run seed
        // activates the default agent), and dispatch offers cards only to Active agents. Named in GAPS.md; the proof sets the state.
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET state = 'active', updated_at = now() WHERE agent_id = $1 AND state IN ('created', 'resting')")
        { Parameters = { new() { Value = engineer } } });
        // Hire writes agent_schedule from the default shift (Mon-Fri 09-17 UTC, curfew 23-07), so a weekend or night run rests the engineer. The proof gives it an all-day schedule (named stand-in).
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent_schedule SET shifts = '[{\"days\":\"Mon,Tue,Wed,Thu,Fri,Sat,Sun\",\"start\":\"00:00\",\"end\":\"23:59\"}]'::jsonb, curfew = NULL WHERE agent_id = $1")
        { Parameters = { new() { Value = engineer } } });
        await batch.ExecuteNonQueryAsync(ct);
    }
}
