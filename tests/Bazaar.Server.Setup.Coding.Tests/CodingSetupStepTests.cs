using Cdax.Status;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Setup.Coding.Tests;

public sealed class CodingSetupStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-codingsetup-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingAudit _audit = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private CodingSetupStep Step(bool audit = true) => new(() => _root, audit ? _audit : null);

    private string ConfigPath => CodingHostConfig.PathFor(_root);

    private static Cdax.Setup.SetupPlan Enabled() =>
        Plans.With(("coding.enabled", "true"), ("coding.repo", "\"repo-1\""), ("coding.git_noreply_email", "\"123+app@users.noreply.example\""));

    [Fact]
    public async Task A_plan_without_coding_settings_writes_nothing()
    {
        var result = await Step().ApplyAsync(new Cdax.Setup.SetupPlan(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task Enabling_writes_the_harness_section_and_one_audit_entry_without_the_values()
    {
        var result = await Step().ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(ConfigPath));
        var harness = json.RootElement.GetProperty("Coding").GetProperty("Harness");
        Assert.True(harness.GetProperty("Enabled").GetBoolean());
        Assert.Equal("repo-1", harness.GetProperty("Repo").GetString());
        Assert.Equal("123+app@users.noreply.example", harness.GetProperty("Git").GetProperty("AppNoreplyEmail").GetString());
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(CodingSetupStep.AuditKind, entry.Kind);
        Assert.DoesNotContain("repo-1", entry.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("noreply", entry.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_default_profile_configures_dotnet_build_test_and_format_commands()
    {
        await Step().ApplyAsync(Enabled(), Plans.Context(), default);

        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(ConfigPath));
        var commands = json.RootElement.GetProperty("Coding").GetProperty("Harness").GetProperty("Checks").GetProperty("Commands");
        Assert.Equal("Build", commands.GetProperty("0").GetProperty("Kind").GetString());
        Assert.Equal("Test", commands.GetProperty("1").GetProperty("Kind").GetString());
        Assert.Equal(["dotnet", "format", "--verify-no-changes"], commands.GetProperty("2").GetProperty("Argv").EnumerateArray().Select(e => e.GetString()));
        Assert.All(commands.EnumerateObject(), c => Assert.True(c.Value.GetProperty("TimeoutSeconds").GetInt32() > 0));
    }

    [Fact]
    public async Task The_none_profile_configures_no_command_and_an_unknown_one_is_refused()
    {
        await Step().ApplyAsync(Plans.With(("coding.enabled", "true"), ("coding.repo", "\"r\""), ("coding.git_noreply_email", "\"a@b.example\""), ("coding.checks", "\"none\"")), Plans.Context(), default);
        using (var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(ConfigPath)))
        {
            Assert.False(json.RootElement.GetProperty("Coding").GetProperty("Harness").TryGetProperty("Checks", out _));
        }

        var bad = await Step().ApplyAsync(Plans.With(("coding.checks", "\"make\"")), Plans.Context("b"), default);
        Assert.False(bad.Succeeded);
        Assert.Contains("coding.checks", bad.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_apply_of_the_same_plan_changes_nothing_and_audits_nothing_more()
    {
        await Step().ApplyAsync(Enabled(), Plans.Context(), default);
        await Step().ApplyAsync(Enabled(), Plans.Context("h2"), default);

        Assert.Single(_audit.Entries);
    }

    [Theory]
    [InlineData("coding.repo", "")]
    [InlineData("coding.git_noreply_email", "")]
    public async Task Enabled_without_the_repo_or_address_is_refused_and_nothing_is_written(string key, string value)
    {
        var plan = Plans.With(("coding.enabled", "true"), ("coding.repo", "\"repo-1\""), ("coding.git_noreply_email", "\"a@b.example\""), (key, $"\"{value}\""));

        var result = await Step().ApplyAsync(plan, Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task A_malformed_address_is_refused_naming_the_key_not_the_value()
    {
        var plan = Plans.With(("coding.enabled", "true"), ("coding.repo", "\"r\""), ("coding.git_noreply_email", "\"not an email\""));

        var result = await Step().ApplyAsync(plan, Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.Contains("coding.git_noreply_email", result.Message!, StringComparison.Ordinal);
        Assert.DoesNotContain("not an email", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Enabling_without_an_audit_log_is_refused()
    {
        var result = await Step(audit: false).ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task A_refusing_audit_log_puts_the_file_back()
    {
        _audit.Fail = true;

        var result = await Step().ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Rollback_restores_the_previous_file()
    {
        await Step().ApplyAsync(Plans.With(("coding.enabled", "false")), Plans.Context("a"), default);
        var before = await File.ReadAllBytesAsync(ConfigPath);
        var step = Step();
        await step.ApplyAsync(Enabled(), Plans.Context("b"), default);

        await step.RollbackAsync(Enabled(), Plans.Context("b"), default);

        Assert.Equal(before, await File.ReadAllBytesAsync(ConfigPath));
    }

    [Fact]
    public async Task Health_is_healthy_when_off_degraded_when_half_configured_and_healthy_when_complete()
    {
        static CodingSetupHealthSource Source(params (string, string?)[] values) =>
            new(new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build());

        var off = (await Source().GetAsync()).Single();
        var half = (await Source(("Coding:Harness:Enabled", "true"), ("Coding:Harness:Repo", "r")).GetAsync()).Single();
        var full = (await Source(("Coding:Harness:Enabled", "true"), ("Coding:Harness:Repo", "r"), ("Coding:Harness:Git:AppNoreplyEmail", "a@b.example")).GetAsync()).Single();

        Assert.Equal(HealthState.Healthy, off.State);
        Assert.Equal(HealthState.Degraded, half.State);
        Assert.Contains("AppNoreplyEmail", half.Detail, StringComparison.Ordinal);
        Assert.Equal(HealthState.Healthy, full.State);
    }
}
