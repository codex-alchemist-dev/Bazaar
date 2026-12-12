using System.Net.Http.Headers;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Vacation from the Company Calendar and the owner emergency bypass, on a real host (docs/design/09 WP8 and WP10; docs/design/24 section 3, C35). Owner ruling
/// 2026-12-12: agents and the system speak in the chat, so each step is read back from the GC over the wire. The two tests share one host and use
/// different agents: Ada's vacation holds and her cover answers a mention in the open; the owner's emergency interrupt calls Eve in and says so in the chat.
/// </summary>
public sealed class VacationTests(VacationFixture env) : IClassFixture<VacationFixture>
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(90);

    private static WireClient NewClient(VacationFixture env) => new(
        new WebSocketWireTransportFactory(env.Host.WireUri),
        new JsonWireCodec(),
        new InMemoryCursorStore(),
        new WireClientOptions { DeviceId = "e2e-vacation", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
        TimeProvider.System);

    private async Task<string> AvailabilityAsync(Guid agentId, CancellationToken ct)
    {
        await using var read = env.Db.CreateCommand("SELECT state FROM availability WHERE agent_id = $1");
        read.Parameters.AddWithValue(agentId);
        return (string?)await read.ExecuteScalarAsync(ct) ?? "none";
    }

    [Fact]
    public async Task A_A_calendar_vacation_is_kept_by_the_scheduler_and_the_cover_answers_for_the_agent_in_the_chat()
    {
        env.RequireRunning();
        var ada = EndToEndFixture.LaneOf("vacation-ada");
        var cody = EndToEndFixture.LaneOf("vacation-cody");
        var ct = TestContext.Current.CancellationToken;

        // The calendar row puts Ada on vacation, and the scheduler keeps her there across several ticks (it used to overwrite a seeded row within one).
        for (var i = 0; i < 60 && await AvailabilityAsync(ada.AgentId, ct) != "vacation"; i++)
        {
            await Task.Delay(500, ct);
        }

        if (await AvailabilityAsync(ada.AgentId, ct) != "vacation")
        {
            throw new Xunit.Sdk.XunitException(Diagnostics());
        }

        await Task.Delay(TimeSpan.FromSeconds(7), ct);
        Assert.Equal("vacation", await AvailabilityAsync(ada.AgentId, ct));

        env.Model.AddScript("Please answer it for them in this chat", "Covering for Ada: the plan looks fine to me.");
        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + ada.GcId.ToString("D"), cts.Token);
        await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(ada.GcId, "Ada, can you look over the release plan?", [ada.AgentId], null), cts.Token);

        var handOver = await ReadUntilAsync(client, m => m.Text.Contains("covering for Ada", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@cody-v", handOver.Text, StringComparison.Ordinal);
        Assert.Contains("on vacation", handOver.Text, StringComparison.Ordinal);

        var reply = await ReadUntilAsync(client, m => m.AuthorId == cody.AgentId, cts.Token);
        Assert.StartsWith("Covering for Ada:", reply.Text, StringComparison.Ordinal);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
        Assert.Equal("vacation", await AvailabilityAsync(ada.AgentId, ct));
    }

    [Fact]
    public async Task B_An_owner_emergency_interrupt_calls_the_vacationing_agent_in_and_the_chat_says_why()
    {
        env.RequireRunning();
        var eve = EndToEndFixture.LaneOf("vacation-eve");
        var ct = TestContext.Current.CancellationToken;
        env.Model.AddScript("emergency", "Eve here: on it, the build is red.");

        var client = NewClient(env);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + eve.GcId.ToString("D"), cts.Token);

        for (var i = 0; i < 60 && await AvailabilityAsync(eve.AgentId, ct) != "vacation"; i++)
        {
            await Task.Delay(500, ct);
        }

        Assert.Equal("vacation", await AvailabilityAsync(eve.AgentId, ct));

        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        using var push = new HttpRequestMessage(HttpMethod.Post, "/company/interrupts/push")
        {
            Content = new StringContent($$"""{"agentId":"{{eve.AgentId:D}}","gcId":"{{eve.GcId:D}}","reason":"Production is down","emergency":true}""", Encoding.UTF8, "application/json"),
        };
        push.Headers.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        var response = await http.SendAsync(push, ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));

        // The chat says why a vacationing agent is working: a message that mentions her and names the emergency tag.
        var line = await ReadUntilAsync(client, m => m.Text.Contains("emergency", StringComparison.OrdinalIgnoreCase) && m.Text.Contains("called in", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@eve-v", line.Text, StringComparison.Ordinal);
        Assert.Contains("on vacation", line.Text, StringComparison.Ordinal);
        Assert.NotEqual(eve.AgentId, line.AuthorId);

        // She is on shift now, and she answers in the same chat.
        var reply = await ReadUntilAsync(client, m => m.AuthorId == eve.AgentId, cts.Token);
        Assert.False(string.IsNullOrWhiteSpace(reply.Text));
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
        Assert.Equal("on_shift", await AvailabilityAsync(eve.AgentId, ct));
    }

    private string Diagnostics() =>
        "Ada never went on vacation.\n" + string.Join('\n', env.Host.Log.Split('\n').Where(l =>
            l.Contains("alendar", StringComparison.OrdinalIgnoreCase) || l.Contains("work-life", StringComparison.OrdinalIgnoreCase) || l.StartsWith("fail", StringComparison.Ordinal) || l.StartsWith("warn", StringComparison.Ordinal)).TakeLast(40));

    private static async Task<WireGcMessage> ReadUntilAsync(WireClient client, Func<WireGcMessage, bool> match, CancellationToken ct)
    {
        while (true)
        {
            var message = await client.Messages.ReadAsync(ct);
            if (match(message))
            {
                return message;
            }
        }
    }
}
