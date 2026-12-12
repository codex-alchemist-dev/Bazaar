using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Server.Agents.Onboarding;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Docs/design/06, "Onboarding of hired agents" [PROPOSED], proven on the real host through the hire route (doc 45 section 1.15b): the owner
/// hires an agent with <c>POST /company/agents</c>, the hire takes one tool-less introduction wake, the introduction lands as a visible
/// message in the agent's home GC, and only then does the agent become Active.
/// </summary>
public sealed class OnboardingHireTests(CompanyGrowthFixture env) : IClassFixture<CompanyGrowthFixture>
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

    private async Task<string?> StateAsync(Guid agent)
    {
        await using var cmd = env.Db.CreateCommand("SELECT state FROM agent WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agent);
        return (string?)await cmd.ExecuteScalarAsync(Ct);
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
    public async Task A_hired_agent_introduces_itself_in_its_home_gc_before_it_becomes_active()
    {
        env.RequireRunning();
        using var http = Owner();

        var hire = await http.PostAsJsonAsync("company/agents", new { name = "Grace", prompt = "You introduce yourself briefly and review code carefully.", role = "Reviewer", models = new[] { "freellmapi:" + StubModelServer.Model } }, Ct);
        var hireBody = await hire.Content.ReadAsStringAsync(Ct);
        Assert.True(hire.StatusCode == HttpStatusCode.Created, $"{(int)hire.StatusCode}: {hireBody}\n{env.Host.Log}");
        using var hired = JsonDocument.Parse(hireBody);
        var agentId = hired.RootElement.GetProperty("agentId").GetGuid();
        var home = OnboardingKeys.HomeGcId(agentId);

        // The hire queues its onboarding item; the introduction is the first thing the agent does.
        Assert.True(
            await WaitAsync(async () => await CountAsync("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'onboarding'", agentId) == 1, TimeSpan.FromSeconds(60)),
            "The hire never queued its onboarding item.");

        // Activation is only allowed once the introduction is visible in the home GC. Poll the state and, the moment it reads active,
        // check the introduction is already there (the pass activates after the reply and the item is done).
        var activeBeforeIntroduction = false;
        var becameActive = await WaitAsync(async () =>
        {
            var state = await StateAsync(agentId);
            if (state != "active") return false;
            if (await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", home, agentId) == 0)
            {
                activeBeforeIntroduction = true;
            }

            return true;
        }, TimeSpan.FromSeconds(90));

        Assert.True(becameActive, $"The hired agent never became Active.\n{env.Host.Log}");
        Assert.False(activeBeforeIntroduction, "The agent became Active before its introduction was in the home GC.");

        // The introduction is a visible message in the home GC, and the onboarding item is done.
        Assert.True(await CountAsync("SELECT count(*) FROM gc_message WHERE gc_id = $1 AND author_id = $2", home, agentId) >= 1, "No introduction in the home GC.");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM inbox_item WHERE agent_id = $1 AND kind = 'onboarding' AND state = 'done'", agentId));

        // The introduction wake offered no tools (read-only floor) and carried the onboarding brief.
        var introductions = env.Model.Requests.Where(r => r.LastUserMessage.Contains("this is your onboarding", StringComparison.Ordinal)).ToList();
        var request = Assert.Single(introductions);
        using var body = JsonDocument.Parse(request.Body);
        Assert.True(!body.RootElement.TryGetProperty("tools", out var tools) || tools.GetArrayLength() == 0, "The introduction wake offered tools.");

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM agent WHERE agent_id = $1 AND role = 'Reviewer'", agentId));
    }
}
