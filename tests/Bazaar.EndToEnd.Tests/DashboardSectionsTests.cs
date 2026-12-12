using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// The start-screen dashboard on a real host (docs/design/02, Since-last-seen dashboard [PROPOSED]; doc 28, Start screen): the four
/// sections built for awaiting you, agents and Kanban, build health and usage answer from the real tables. The figures are read before and
/// after rows are seeded, so each section is proved to move with the data.
/// </summary>
public sealed class DashboardSectionsTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private static async Task<JsonDocument> GetAsync(EndToEndFixture env, string query, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        using var request = new HttpRequestMessage(HttpMethod.Get, "dashboard/since-last-seen" + query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}\n{env.Host.Log}");
        return JsonDocument.Parse(body);
    }

    private static Dictionary<string, Dictionary<string, string>> Sections(JsonDocument doc) =>
        doc.RootElement.GetProperty("sections").EnumerateArray().ToDictionary(
            s => s.GetProperty("title").GetString()!,
            s => s.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("label").GetString()!, i => i.GetProperty("value").GetString()!));

    private static long N(Dictionary<string, Dictionary<string, string>> s, string section, string label) =>
        long.Parse(s[section][label], System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task The_four_sections_answer_from_real_data_and_move_with_it()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var lane = EndToEndFixture.LaneOf("board");
        var before = Sections(await GetAsync(env, "", ct));

        Assert.Contains("Awaiting you", before.Keys);
        Assert.Contains("Agents and Kanban", before.Keys);
        Assert.Contains("Usage today", before.Keys);

        var project = Guid.CreateVersion7();
        await using (var seed = env.Db.CreateBatch())
        {
            seed.BatchCommands.Add(new NpgsqlBatchCommand(
                "INSERT INTO approval (id, agent_id, session_id, tool, args_hash, payload, status, requested_at, expires_at) VALUES ($1, $2, $3, 'git.push', $4, '{}'::jsonb, 'pending', now(), now() + interval '1 hour')")
            { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = lane.AgentId.ToString() }, new() { Value = Guid.CreateVersion7() }, new() { Value = new byte[32] } } });
            foreach (var (state, gate) in new[] { ("review", "owner"), ("review", "none"), ("ready", "none"), ("in_progress", "none"), ("done", "none") })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, gate, origin_gc_id) VALUES ($1, $2, $3, $4, $5, $6)")
                { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = project }, new() { Value = "dashboard " + state }, new() { Value = state }, new() { Value = gate }, new() { Value = lane.GcId } } });
            }

            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO guard_event (kind, counters) VALUES ('ping_pong', '{}'::jsonb)"));
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO ward_stay (id, agent_id, trigger, admitted_at) VALUES ($1, $2, 'loop_guard', now())")
            { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = lane.AgentId } } });
            // Presence rows for two agents (one on shift, one resting) and three gateway calls today.
            foreach (var (agent, availability) in new[] { (Guid.CreateVersion7(), "on_shift"), (Guid.CreateVersion7(), "off") })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand(
                    "INSERT INTO agent_activity (agent_id, revision, availability, overlay, presence, activity_kind, since, updated_at) VALUES ($1, 0, $2, 'none', 'online', 'idle', now(), now())")
                { Parameters = { new() { Value = agent }, new() { Value = availability } } });
            }

            for (var i = 0; i < 3; i++)
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand(
                    "INSERT INTO gw_usage (ts, agent_id, turn_id, provider_id, key_ref, model_id, identity, input, cache_write_5m, cache_write_1h, cache_read, output, thinking, latency_ms, status, estimated) "
                    + "SELECT now(), $1, 'dash-turn-' || $2, id, 'dash-key', 'dash-model', 'native', 1000, 0, 0, 0, 200, 0, 300, 'success', false FROM gw_provider LIMIT 1")
                { Parameters = { new() { Value = lane.AgentId.ToString() }, new() { Value = i.ToString(System.Globalization.CultureInfo.InvariantCulture) } } });
            }

            await seed.ExecuteNonQueryAsync(ct);
        }

        using var afterDoc = await GetAsync(env, "?since=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O")), ct);
        var after = Sections(afterDoc);
        Assert.Equal(N(before, "Awaiting you", "Approvals pending") + 1, N(after, "Awaiting you", "Approvals pending"));
        Assert.Equal(N(before, "Awaiting you", "Cards in Review") + 1, N(after, "Awaiting you", "Cards in Review"));
        Assert.Equal(N(before, "Awaiting you", "Agents in the Psych Ward") + 1, N(after, "Awaiting you", "Agents in the Psych Ward"));
        Assert.Equal(N(before, "Agents and Kanban", "Ready") + 1, N(after, "Agents and Kanban", "Ready"));
        Assert.Equal(N(before, "Agents and Kanban", "In progress") + 1, N(after, "Agents and Kanban", "In progress"));
        Assert.Equal(N(before, "Agents and Kanban", "Review") + 2, N(after, "Agents and Kanban", "Review"));
        Assert.True(N(after, "Agents and Kanban", "Done since last seen") >= 1);
        Assert.True(N(after, "Agents and Kanban", "Loop-guard trips since last seen") >= 1);
        Assert.Equal(N(before, "Agents and Kanban", "Agents on shift") + 1, N(after, "Agents and Kanban", "Agents on shift"));
        Assert.Equal(N(before, "Agents and Kanban", "Agents resting") + 1, N(after, "Agents and Kanban", "Agents resting"));
        Assert.Equal(N(before, "Usage today", "Calls today") + 3, N(after, "Usage today", "Calls today"));
        Assert.Equal(N(before, "Usage today", "Tokens today") + 3600, N(after, "Usage today", "Tokens today"));
        // The seeded model has no price row, so the cost is unknown, never a made-up zero.
        Assert.Equal("unknown", after["Usage today"]["Estimated cost today"]);

        // The response is the model the client's dashboard pane reads; a run that sets the path keeps it for the headless screenshot test.
        if (Environment.GetEnvironmentVariable("BAZAAR_DASHBOARD_JSON") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, afterDoc.RootElement.GetRawText(), ct);
        }
    }

    [Fact]
    public async Task A_bad_since_is_a_400()
    {
        env.RequireRunning();
        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        using var request = new HttpRequestMessage(HttpMethod.Get, "dashboard/since-last-seen?since=nope");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }
}
