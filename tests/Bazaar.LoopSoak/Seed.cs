using System.Text.Json;
using Npgsql;

namespace Bazaar.LoopSoak;

/// <summary>
/// What a fresh install still has no path for (named stand-ins, tests/Bazaar.EndToEnd.Tests/GAPS.md row 13): every hired agent set Active (nothing runs the doc 06 onboarding
/// checklist), the golden image and VM row the process guest registers its channel for (hire creates no VM row on a host without a hypervisor, doc 16), three active roadmap
/// objectives in the Vault index (the objective proposer reads them), and the compressed work schedule: a repeating cycle of work and rest inside every day, so the real shift
/// scheduler, resting service and wake gate run many shifts and rests per hour. Idempotent.
/// </summary>
public static class Seed
{
    /// <summary>The roles that code (dispatch is limited to them, the host gets a harness model and a process guest for each).</summary>
    public static readonly string[] Coders = ["Backend Engineer", "Test Engineer"];

    public static Guid VmIdOf(int i) => new($"50a40000-0000-4000-8000-0000000004a{i + 1}");

    public static readonly Guid ImageId = new("50a40000-0000-4000-8000-0000000004a2");
    public static readonly string[] Objectives = ["loop-docs", "loop-tests", "loop-tools"];

    public static async Task RunAsync(NpgsqlDataSource db, Options o, CancellationToken ct)
    {
        var (_, vault) = IntakeFile.Read(o.Require("intake"));
        var cycle = o.GetInt("cycle-minutes", 30);
        var work = o.GetInt("work-minutes", 20);
        var stagger = o.GetInt("stagger-minutes", 5);
        var roster = new List<(Guid Id, string Name)>();
        await using (var cmd = db.CreateCommand("SELECT agent_id, name FROM agent WHERE state <> 'retired' ORDER BY name"))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                roster.Add((reader.GetGuid(0), reader.GetString(1)));
            }
        }

        var index = 0;
        foreach (var (id, name) in roster)
        {
            // The first-run Claude agent keeps its shipped schedule; the roster works the compressed cycle, the last two roles offset by a few minutes so shifts overlap only partly.
            if (name == "Claude")
            {
                continue;
            }

            var shifts = Shifts(cycle, work, index++ >= 2 ? stagger : 0);
            await using var cmd = db.CreateCommand("INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew) VALUES ($1, 'UTC', $2::jsonb, '{}'::jsonb, NULL) ON CONFLICT (agent_id) DO UPDATE SET shifts = EXCLUDED.shifts, curfew = NULL, updated_at = now()");
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(shifts);
            await cmd.ExecuteNonQueryAsync(ct);
            // Hires reach Active through onboarding (doc 06): one tool-less wake, then the onboarding pass. Wait for it; on a build without onboarding a 'created' hire is set Active (named stand-in).
            await WaitActiveAsync(db, id, name, ct);
            if (Array.IndexOf(Coders, name) is var coder and >= 0)
            {
                await using var vm = db.CreateBatch();
                vm.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO golden_image (id, os, version, sha256, guest_agent_version, state) VALUES ($1, 'linux', 1, repeat('0', 64), '0.0.0', 'Ready') ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = ImageId } } });
                vm.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO environment_vm (id, agent_id, os, parent_image_id, backend_ref, state, vcpu, memory_mb, disk_cap_gb) VALUES ($1, $2, 'linux', $3, 'process-guest-1', 'Running', 1, 512, 4) ON CONFLICT DO NOTHING")
                { Parameters = { new() { Value = VmIdOf(coder) }, new() { Value = id }, new() { Value = ImageId } } });
                await vm.ExecuteNonQueryAsync(ct);
                Console.WriteLine($"coder {coder} {id:D}");
            }

            Console.WriteLine($"agent {id:D} {name} schedule {cycle}/{work} min");
        }

        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES ($1, 'roadmap/phases/loop.md', 'Loop soak phase', 'plan', 'roadmap', '{\"kind\":\"phase\",\"status\":\"active\"}'::jsonb) ON CONFLICT DO NOTHING")
        { Parameters = { new() { Value = vault } } });
        foreach (var obj in Objectives)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand($"INSERT INTO vault_docs (vault_id, path, title, type, area, frontmatter) VALUES ($1, 'roadmap/objectives/{obj}.md', $2, 'plan', 'roadmap', '{{\"kind\":\"objective\",\"phase\":\"loop\",\"status\":\"active\",\"depends_on\":[]}}'::jsonb) ON CONFLICT DO NOTHING")
            { Parameters = { new() { Value = vault }, new() { Value = "Objective " + obj } } });
        }

        await batch.ExecuteNonQueryAsync(ct);
    }

    private static async Task WaitActiveAsync(NpgsqlDataSource db, Guid id, string name, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(8);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await using var cmd = db.CreateCommand("SELECT state FROM agent WHERE agent_id = $1");
            cmd.Parameters.AddWithValue(id);
            var state = await cmd.ExecuteScalarAsync(ct) as string;
            if (state is "active" or "resting")
            {
                return;
            }

            if (state == "created" && DateTimeOffset.UtcNow > deadline.AddMinutes(-7))
            {
                await using var force = db.CreateCommand("UPDATE agent SET state = 'active', updated_at = now() WHERE agent_id = $1 AND state = 'created'");
                force.Parameters.AddWithValue(id);
                await force.ExecuteNonQueryAsync(ct);
                Console.WriteLine($"stand-in: {name} was still Created after a minute, set Active");
                return;
            }

            await Task.Delay(2000, ct);
        }

        Console.WriteLine($"{name} did not reach Active within 8 minutes");
    }

    /// <summary>The work windows of one day: every <paramref name="cycle"/> minutes a window of <paramref name="work"/> minutes, shifted by <paramref name="offset"/>; a window that crosses midnight is split.</summary>
    public static string Shifts(int cycle, int work, int offset)
    {
        var windows = new List<object>();
        const string days = "Mon,Tue,Wed,Thu,Fri,Sat,Sun";
        static string Hm(int m) => $"{m / 60:00}:{m % 60:00}";
        for (var start = offset; start < 1440 + offset; start += cycle)
        {
            var s = start % 1440;
            var e = s + work;
            if (e <= 1440)
            {
                windows.Add(new { days, start = Hm(s), end = e == 1440 ? "23:59" : Hm(e) });
            }
            else
            {
                windows.Add(new { days, start = Hm(s), end = "23:59" });
                windows.Add(new { days, start = "00:00", end = Hm(e - 1440) });
            }
        }

        return JsonSerializer.Serialize(windows);
    }

    /// <summary>True when <paramref name="minuteOfDay"/> (UTC) lies inside a work window for the agent's offset. Used to count turns that started off shift.</summary>
    public static bool OnShift(int minuteOfDay, int cycle, int work, int offset) => (((minuteOfDay - offset) % cycle) + cycle) % cycle < work;
}
