using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>Switches the red-alert call-in on with a one-second pass (docs/design/09, "Red-alert call-in" [PROPOSED]).</summary>
public sealed class CallInFixture : EndToEndFixture
{
    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--Bazaar:WorkLife:AlertCallIn:Enabled=true",
        "--Bazaar:WorkLife:AlertCallIn:PassIntervalSeconds=1",
        "--Bazaar:WorkLife:AlertCallIn:SecondCallInAfterSeconds=10",
    ];
}

/// <summary>
/// A red alert that repeats unanswered calls its owning agent in at night (docs/design/09, "Red-alert call-in" [PROPOSED, owner 2026-12-12]).
/// The agent's shift is on another day, so it rests; the alert's history is compressed to three repeats in the last two minutes. The real host
/// writes one <c>alert_callin</c> wake, the agent takes its turn through the gateway, and then rests again. An alert with only two repeats
/// calls nobody. Stand-ins (GAPS.md): the alert rows are written straight into the schema, since no producer raises a red alert for a lane agent.
/// </summary>
public sealed class RedAlertCallInTests(CallInFixture env) : IClassFixture<CallInFixture>
{
    [Fact]
    public async Task A_red_alert_repeated_three_times_calls_the_resting_owner_in_for_one_turn_and_it_rests_again()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var called = EndToEndFixture.LaneOf("callin").AgentId;
        var quiet = EndToEndFixture.LaneOf("callin-two").AgentId;
        await RestAsync(called, ct);
        await RestAsync(quiet, ct);

        var now = DateTimeOffset.UtcNow;
        var alert = await RaiseAsync(called, 3, now, ct);
        await RaiseAsync(quiet, 2, now, ct);

        Assert.True(await WaitAsync($"SELECT count(*)::text FROM inbox_item WHERE agent_id = '{called}' AND kind = 'alert_callin' AND state = 'done'", "1", ct),
            await DiagnosticsAsync(called, ct));
        // The agent took a turn although its shift is another day, and the wake names the alert (ids only).
        Assert.Equal("alert:" + alert.ToString("N"), await ScalarAsync($"SELECT source_ref FROM inbox_item WHERE agent_id = '{called}' AND kind = 'alert_callin'", ct));
        Assert.True(await WaitAsync($"SELECT count(*)::text FROM turn WHERE agent_id = '{called}'", "1", ct), await DiagnosticsAsync(called, ct));

        // Back at rest once the turn is done (the pass releases after two quiet passes).
        Assert.True(await WaitAsync($"SELECT state FROM agent WHERE agent_id = '{called}'", "resting", ct), await DiagnosticsAsync(called, ct));

        // The alert with two repeats called nobody, and the called agent was woken once, not again.
        Assert.Equal("0", await ScalarAsync($"SELECT count(*)::text FROM inbox_item WHERE agent_id = '{quiet}'", ct));
        await Task.Delay(TimeSpan.FromSeconds(4), ct);
        Assert.Equal("1", await ScalarAsync($"SELECT count(*)::text FROM inbox_item WHERE agent_id = '{called}' AND kind = 'alert_callin'", ct));
    }

    [Fact]
    public async Task An_alert_nobody_answers_calls_the_primary_then_the_cover_once_and_both_are_said_in_the_General_chat()
    {
        env.RequireRunning();
        var ct = TestContext.Current.CancellationToken;
        var primary = EndToEndFixture.LaneOf("callin-primary").AgentId;
        var cover = EndToEndFixture.LaneOf("callin-cover").AgentId;
        var general = EndToEndFixture.LaneOf("callin-general").GcId;
        await RestAsync(primary, ct);
        await RestAsync(cover, ct);
        await using (var batch = env.Db.CreateBatch())
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent_schedule SET cover_agent_id = $1 WHERE agent_id = $2") { Parameters = { new() { Value = cover }, new() { Value = primary } } });
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO firstrun_seed (kind, entity_id) VALUES ('general_gc', $1) ON CONFLICT (kind) DO UPDATE SET entity_id = EXCLUDED.entity_id") { Parameters = { new() { Value = general } } });
            await batch.ExecuteNonQueryAsync(ct);
        }

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-callin", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(150));
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + general.ToString("D"), cts.Token);

        var alert = await RaiseAsync(primary, 3, DateTimeOffset.UtcNow, ct);

        // The chat says who is called in, first the primary, then (the alert still open) the cover, and says the second is the last.
        var seen = new List<WireGcMessage>();
        while (seen.Count < 2)
        {
            var message = await client.Messages.ReadAsync(cts.Token);
            if (message.Text.Contains(alert.ToString("D"), StringComparison.Ordinal) && message.Text.Contains("is called in outside their shift", StringComparison.Ordinal))
            {
                seen.Add(message);
            }
        }

        Assert.Contains("(primary, call-in 1 of 2)", seen[0].Text, StringComparison.Ordinal);
        Assert.Contains("(cover, call-in 2 of 2)", seen[1].Text, StringComparison.Ordinal);
        Assert.Contains("last call-in", seen[1].Text, StringComparison.Ordinal);
        Assert.All(seen, m => Assert.Empty(m.Mentions));
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }

        // The cover took its turn on the second wake; the primary took one on the first; nobody is called a third time.
        Assert.True(await WaitAsync($"SELECT count(*)::text FROM inbox_item WHERE agent_id = '{cover}' AND kind = 'alert_callin' AND state = 'done'", "1", ct), await DiagnosticsAsync(cover, ct));
        Assert.Equal("alert:" + alert.ToString("N") + ":2", await ScalarAsync($"SELECT source_ref FROM inbox_item WHERE agent_id = '{cover}' AND kind = 'alert_callin'", ct));
        await Task.Delay(TimeSpan.FromSeconds(15), ct);
        Assert.Equal("2", await ScalarAsync($"SELECT count(*)::text FROM inbox_item WHERE kind = 'alert_callin' AND source_ref LIKE 'alert:{alert:N}%'", ct));
    }

    /// <summary>Gives the agent a one-hour shift on a day that is not today, marks it Resting and off shift.</summary>
    private async Task RestAsync(Guid agent, CancellationToken ct)
    {
        var day = DateTime.UtcNow.AddDays(3).DayOfWeek.ToString()[..3];
        await using var batch = env.Db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "INSERT INTO agent_schedule (agent_id, tz, shifts, breaks, curfew) VALUES ($1, 'UTC', $2::jsonb, '{}'::jsonb, NULL) ON CONFLICT (agent_id) DO UPDATE SET shifts = EXCLUDED.shifts")
        { Parameters = { new() { Value = agent }, new() { Value = $$"""[{"days":"{{day}}","start":"00:00","end":"01:00"}]""" } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "INSERT INTO availability (agent_id, state, reason) VALUES ($1, 'off', 'e2e off shift') ON CONFLICT (agent_id) DO UPDATE SET state = 'off'")
        { Parameters = { new() { Value = agent } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("UPDATE agent SET state = 'resting' WHERE agent_id = $1") { Parameters = { new() { Value = agent } } });
        await batch.ExecuteNonQueryAsync(ct);
    }

    private async Task<Guid> RaiseAsync(Guid agent, int repeats, DateTimeOffset now, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using var batch = env.Db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "INSERT INTO alert (alert_id, producer, kind, fingerprint, tier_key, state, subject_ref, source_trust, owning_role, subject_owner_id, opened_at, last_raised_at) " +
            "VALUES ($1, 'kodo', 'kodo.critical', $2, 'red', 'open', 'service:e2e', 'clean', 'owner', $3, $4, $4)")
        { Parameters = { new() { Value = id }, new() { Value = "e2e:" + id.ToString("N") }, new() { Value = agent.ToString("D") }, new() { Value = now - TimeSpan.FromMinutes(repeats) } } });
        string[] kinds = ["opened", "raised", "reminder", "reminder"];
        for (var i = 0; i < repeats; i++)
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO alert_event (alert_id, kind, actor_kind, actor_id, at) VALUES ($1, $2, 'system', 'kodo', $3)")
            { Parameters = { new() { Value = id }, new() { Value = kinds[i] }, new() { Value = now - TimeSpan.FromMinutes(repeats - i) } } });
        }

        await batch.ExecuteNonQueryAsync(ct);
        return id;
    }

    private async Task<string?> ScalarAsync(string sql, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        return (await cmd.ExecuteScalarAsync(ct))?.ToString();
    }

    private async Task<bool> WaitAsync(string sql, string expected, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync(sql, ct) == expected)
            {
                return true;
            }

            await Task.Delay(500, ct);
        }

        return false;
    }

    private async Task<string> DiagnosticsAsync(Guid agent, CancellationToken ct) =>
        $"agent state={await ScalarAsync($"SELECT state FROM agent WHERE agent_id = '{agent}'", ct)}; " +
        $"inbox={await ScalarAsync($"SELECT string_agg(kind || ':' || state, ',') FROM inbox_item WHERE agent_id = '{agent}'", ct)}; host log tail:\n{env.Host.Log}";
}
