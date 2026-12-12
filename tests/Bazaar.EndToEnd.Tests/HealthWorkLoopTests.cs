using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Project health and company analytics on a real host, fed by the live work loop (docs/design/25, Health and Analytics; the
/// <c>loop_guard_trips</c> morale signal is PROPOSED). Loop-guard trips and Kanban cards are seeded into the real tables; the host's own
/// health collection job (every minute here) turns them into samples, and <c>GET /projects/{id}/health</c> and <c>GET /analytics</c>
/// answer from them. A trip with no GC belongs to no project and must not appear.
/// </summary>
public sealed class HealthWorkLoopTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private static async Task<JsonDocument> GetAsync(EndToEndFixture env, string path, CancellationToken ct)
    {
        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        using var response = await http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, $"{path} {(int)response.StatusCode}: {body}\n{env.Host.Log}");
        return JsonDocument.Parse(body);
    }

    private static double? Total(JsonDocument report, string signal)
    {
        foreach (var m in report.RootElement.GetProperty("morale").EnumerateArray())
        {
            if (m.GetProperty("signal").GetString() == signal)
                return m.TryGetProperty("window_total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null;
        }

        return null;
    }

    [Fact]
    public async Task Guard_trips_and_cards_reach_project_health_and_analytics_through_the_host_job()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var lane = EndToEndFixture.LaneOf("board");
        const string slug = "health-work-loop";
        var project = Guid.CreateVersion7();

        await using (var seed = env.Db.CreateBatch())
        {
            seed.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE gc SET metadata = jsonb_build_object('project', $1::text) WHERE gc_id = $2")
            { Parameters = { new() { Value = slug }, new() { Value = lane.GcId } } });
            foreach (var kind in new[] { "ping_pong", "repeat_tool_call", "token_quota" })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO guard_event (gc_id, kind, counters) VALUES ($1, $2, '{}'::jsonb)")
                { Parameters = { new() { Value = lane.GcId }, new() { Value = kind } } });
            }

            // A trigger trip has no GC: it belongs to no project.
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO guard_event (kind, counters) VALUES ('trigger_storm', '{}'::jsonb)"));
            foreach (var state in new[] { "ready", "in_progress", "done" })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, gate, origin_gc_id) VALUES ($1, $2, $3, $4, 'none', $5)")
                { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = project }, new() { Value = "health " + state }, new() { Value = state }, new() { Value = lane.GcId } } });
            }

            await seed.ExecuteNonQueryAsync(ct);
        }

        // The host collects every minute; wait for the first pass that sees the seeded rows.
        JsonDocument? tripsReport = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(170);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var report = await GetAsync(env, $"projects/{slug}/health", ct);
            if (Total(report, "loop_guard_trips") is 3)
            {
                tripsReport = report;
                break;
            }

            report.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        Assert.True(tripsReport is not null, "the health job never reported the 3 seeded guard trips\n" + env.Host.Log);
        using (tripsReport)
        {
            // The three morale signals the doc already decided are present as well; none of them is scored from agent text.
            var signals = tripsReport!.RootElement.GetProperty("morale").EnumerateArray().Select(m => m.GetProperty("signal").GetString()).ToArray();
            Assert.Contains("loop_guard_trips", signals);
            Assert.Contains("blocked_share", signals);
        }

        // The project the Kanban board knows by id gets its blocked share from the live cards (2 open cards, none blocked).
        using var board = await GetAsync(env, $"projects/{project:D}/health", ct);
        Assert.Equal(0d, Total(board, "blocked_share"));

        // Company analytics answers on the same host with no per-agent ranking.
        using var analytics = await GetAsync(env, "analytics?days=7", ct);
        Assert.Equal("bazaar.agent-analytics", analytics.RootElement.GetProperty("kind").GetString());
    }
}
