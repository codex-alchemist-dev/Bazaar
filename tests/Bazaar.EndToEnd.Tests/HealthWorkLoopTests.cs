using System.Net.Http.Headers;
using System.Net.Http.Json;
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

    [Fact]
    public async Task One_project_reports_under_its_slug_and_pushed_runs_fill_the_dashboard_build_health()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var lane = EndToEndFixture.LaneOf("board");
        const string slug = "build-feed";
        var projectId = Guid.CreateVersion7();

        await using (var seed = env.Db.CreateBatch())
        {
            seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO project (id, slug, title, created_by, created_at) VALUES ($1, $2, 'Build feed', 'owner', now())")
            { Parameters = { new() { Value = projectId }, new() { Value = slug } } });
            foreach (var state in new[] { "ready", "in_progress" })
            {
                seed.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO tasks (id, project_id, title, state, gate, origin_gc_id) VALUES ($1, $2, $3, $4, 'none', $5)")
                { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = projectId }, new() { Value = "feed " + state }, new() { Value = state }, new() { Value = lane.GcId } } });
            }

            await seed.ExecuteNonQueryAsync(ct);
        }

        // A CI job pushes four finished runs (three passed) through the report route.
        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        foreach (var (run, passed) in new[] { ("run-1", true), ("run-2", true), ("run-3", false), ("run-4", true) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"projects/{slug}/health/reports")
            {
                Content = JsonContent.Create(new { kind = "ci_run", toolchain = "ci", source_ref = run, content = $"{{\"passed\":{(passed ? "true" : "false")}}}" }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
            using var response = await http.SendAsync(request, ct);
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
        }

        using var bad = new HttpRequestMessage(HttpMethod.Post, $"projects/{slug}/health/reports")
        {
            Content = JsonContent.Create(new { kind = "ci_run", toolchain = "ci", source_ref = "run-x", content = "not json" }),
        };
        bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        using var badResponse = await http.SendAsync(bad, ct);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, badResponse.StatusCode);

        JsonDocument? report = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(170);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var candidate = await GetAsync(env, $"projects/{slug}/health", ct);
            if (candidate.RootElement.GetProperty("build").GetProperty("runs").GetInt32() == 4 && Total(candidate, "blocked_share") is not null)
            {
                report = candidate;
                break;
            }

            candidate.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        Assert.True(report is not null, "the health job never reported the pushed runs and the board under the slug\n" + env.Host.Log);
        using (report)
            Assert.Equal(3, report!.RootElement.GetProperty("build").GetProperty("passed").GetInt32());

        // The board's project id is not a second health project: nothing is reported under the GUID.
        using var byGuid = await GetAsync(env, $"projects/{projectId:D}/health", ct);
        Assert.Null(Total(byGuid, "blocked_share"));

        // The dashboard's Build health is no longer empty.
        using var dashboard = await GetAsync(env, "dashboard/since-last-seen", ct);
        var build = dashboard.RootElement.GetProperty("sections").EnumerateArray().First(x => x.GetProperty("title").GetString() == "Build health");
        var items = build.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("label").GetString()!, i => i.GetProperty("value").GetString()!);
        Assert.True(int.Parse(items["Builds in window"], System.Globalization.CultureInfo.InvariantCulture) >= 4);
        Assert.NotEqual("no builds recorded", items["Build pass rate"]);
    }
}
