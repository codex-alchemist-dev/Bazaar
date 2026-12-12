using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// GAPS.md gap 2, the run-time half (docs/design/45 section 1.15b): on a host with no agent and no chat, the owner adds an agent and opens a
/// chat through the host's HTTP routes, the hire onboards and becomes Active, and the new agent answers a mention in the new chat.
/// </summary>
public sealed class CompanyGrowthTests(CompanyGrowthFixture env) : IClassFixture<CompanyGrowthFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Owner()
    {
        var http = new HttpClient { BaseAddress = env.Host.HttpBase, Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);
        return http;
    }

    private async Task<long> CountAsync(string sql, params object[] args)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var arg in args) cmd.Parameters.AddWithValue(arg);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<bool> WaitAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < until)
        {
            if (await condition()) return true;
            await Task.Delay(250, Ct);
        }

        return await condition();
    }

    [Fact]
    public async Task The_owner_adds_an_agent_and_a_chat_at_run_time_and_the_agent_answers()
    {
        env.RequireRunning();
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM agent"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM gc"));
        using var http = Owner();

        var hire = await http.PostAsJsonAsync("company/agents", new { name = "Ada", prompt = "You review code carefully and answer briefly.", role = "Reviewer", models = new[] { "freellmapi:" + StubModelServer.Model } }, Ct);
        var hireBody = await hire.Content.ReadAsStringAsync(Ct);
        Assert.True(hire.StatusCode == HttpStatusCode.Created, $"{(int)hire.StatusCode}: {hireBody}\n{env.Host.Log}");
        using var hired = JsonDocument.Parse(hireBody);
        var agentId = hired.RootElement.GetProperty("agentId").GetGuid();

        // The hire onboards first (doc 06), and only then is Active.
        Assert.True(
            await WaitAsync(async () => await CountAsync("SELECT count(*) FROM agent WHERE agent_id = $1 AND state = 'active'", agentId) == 1, TimeSpan.FromSeconds(90)),
            "The hired agent never became Active.");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM agent WHERE agent_id = $1 AND role = 'Reviewer'", agentId));

        var chat = await http.PostAsJsonAsync("company/chats", new { title = "Launch plan", agentIds = new[] { agentId } }, Ct);
        var chatBody = await chat.Content.ReadAsStringAsync(Ct);
        Assert.True(chat.StatusCode == HttpStatusCode.Created, $"{(int)chat.StatusCode}: {chatBody}");
        using var chatJson = JsonDocument.Parse(chatBody);
        var gcId = chatJson.RootElement.GetProperty("gcId").GetGuid();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM gc_member WHERE gc_id = $1 AND principal_id = $2", gcId, agentId));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM gc_member WHERE gc_id = $1 AND principal_id = $2", gcId, EndToEndFixture.OwnerId));

        var dm = await http.PostAsJsonAsync("company/chats", new { kind = "dm", agentIds = new[] { agentId } }, Ct);
        Assert.Equal(HttpStatusCode.Created, dm.StatusCode);

        // Refusals: unknown agent, blank title.
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("company/chats", new { title = "x", agentIds = new[] { Guid.NewGuid() } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("company/chats", new { title = " " }, Ct)).StatusCode);

        // The new agent answers a mention in the new chat.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMinutes(3));
        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri),
            new JsonWireCodec(),
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-growth", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + gcId.ToString("D"), cts.Token);
        var sent = await client.RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(gcId, "Ada, welcome. What should we review first?", [agentId], null), cts.Token);
        Assert.True(sent.N >= 1);
        Assert.True(
            await WaitAsync(async () => await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", gcId, agentId) >= 1, TimeSpan.FromSeconds(90)),
            "The agent added at run time did not answer a mention in the chat made at run time.");

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit_log WHERE kind = 'company.agent_added'"));
        Assert.True(await CountAsync("SELECT count(*) FROM audit_log WHERE kind = 'company.chat_created'") >= 2);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }
}
