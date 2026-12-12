using System.Text.Json;
using Bazaar.Server.Agents.Turns.Tools;

namespace Bazaar.Skills.Tests;

public sealed class SkillsLoadToolTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    private static async Task<JsonElement> CallAsync(SkillsFixture f, string json, Guid? agent = null)
    {
        var tool = new SkillsLoadTool(f.Service);
        var context = new ToolCallContext(agent ?? SkillsFixture.Agent, Guid.NewGuid(), Guid.NewGuid());
        using var args = JsonDocument.Parse(json);
        return JsonElement.Parse(await tool.ExecuteAsync(args.RootElement.Clone(), context, _ct));
    }

    [Theory]
    [InlineData(SkillSourceTrust.External, "hard")]
    [InlineData(SkillSourceTrust.Agent, "soft")]
    [InlineData(SkillSourceTrust.Owner, "none")]
    public async Task The_result_is_labelled_with_its_taint_and_digest(SkillSourceTrust trust, string taint)
    {
        using var f = new SkillsFixture(settings: SkillSettingsSnapshot.Defaults with { AllowAgentAuthored = true });
        var digest = await f.ApprovedAsync("alpha", trust);

        var result = await CallAsync(f, """{"name":"alpha"}""");

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(taint, result.GetProperty("taint").GetString());
        Assert.Equal(digest, result.GetProperty("digest").GetString());
        Assert.Contains("Steps.", result.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Skill_text_from_an_imported_bundle_is_hard_tainted()
    {
        using var f = new SkillsFixture();
        await f.ApprovedAsync("imported", SkillSourceTrust.External);

        var result = await CallAsync(f, """{"name":"imported"}""");

        Assert.Equal("hard", result.GetProperty("taint").GetString());
        Assert.Equal("external", result.GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_missing_grant_a_quarantined_skill_and_a_bad_argument_all_refuse_without_throwing()
    {
        using var f = new SkillsFixture();
        await f.ApprovedAsync("alpha");
        f.Write("quar", "SKILL.md", "# Q");
        await f.Service.RegisterAsync("quar", SkillSourceTrust.Owner, "o", _ct);
        await f.Service.GrantAsync(SkillsFixture.Agent, "quar", "o", _ct);

        Assert.False((await CallAsync(f, """{"name":"alpha"}""", Guid.NewGuid())).GetProperty("ok").GetBoolean());
        Assert.False((await CallAsync(f, """{"name":"quar"}""")).GetProperty("ok").GetBoolean());
        Assert.False((await CallAsync(f, """{"name":42}""")).GetProperty("ok").GetBoolean());
        Assert.False((await CallAsync(f, """[]""")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_tampered_skill_reports_an_integrity_failure_and_no_text()
    {
        using var f = new SkillsFixture();
        await f.ApprovedAsync("alpha");
        f.Write("alpha", "SKILL.md", "changed");

        var result = await CallAsync(f, """{"name":"alpha"}""");

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Contains("integrity", result.GetProperty("error").GetString());
        Assert.False(result.TryGetProperty("text", out _));
    }

    [Fact]
    public async Task The_tool_cannot_be_called_outside_the_dispatcher()
    {
        using var f = new SkillsFixture();
        var tool = new SkillsLoadTool(f.Service);
        using var doc = JsonDocument.Parse("""{"name":"alpha"}""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => ((ITool)tool).ExecuteAsync(doc.RootElement, _ct));
    }
}
