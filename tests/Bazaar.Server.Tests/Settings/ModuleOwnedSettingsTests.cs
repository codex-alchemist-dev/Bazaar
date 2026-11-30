using Bazaar.Archive.Book;
using Bazaar.Server.Analytics;
using Bazaar.Server.Council;
using Bazaar.Server.GeneticMemory.Abstractions;
using Bazaar.Server.Hive.Abstractions;
using Bazaar.Server.Health;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

public sealed class ModuleOwnedSettingsTests
{
    [Fact]
    public void Known_registry_holds_every_doc_25_key()
    {
        var names = BuiltInSettingRegistries.Known.Definitions.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

        IReadOnlyList<SettingDefinition> owned =
        [.. HiveReviewWindowSettings.All, .. AnalyticsSettings.All, .. HealthSettings.All, .. ArchiveBookSettings.All, .. CouncilSharedSettings.All, .. GmtSettings.All];
        Assert.Equal(owned.Count, owned.Count(d => names.Contains(d.Name)));
        Assert.Contains("hive.grant_review_days", names);
        Assert.Contains("analytics.agent_metrics_visibility", names);
        Assert.Contains("analytics.morale_signals", names);
        Assert.Contains("health.coverage_drop_points", names);
        Assert.Contains("health.build_failure_streak", names);
        Assert.Contains("archive.chapter_cadence", names);
        Assert.Contains("archive.include_human_text", names);
        Assert.Contains("archive.include_council_reasons", names);
        Assert.Contains("council.bigger_change_classes", names);
        Assert.Contains("gmt.lesson_reviewer", names);
        Assert.Contains("metrics.raw_retention_days", names);
    }

    [Fact]
    public void Defaults_match_the_doc_25_table()
    {
        Assert.Equal("30", HiveReviewWindowSettings.GrantReviewDays.DefaultValueJson);
        Assert.Equal("\"owner_plus_self\"", AnalyticsSettings.AgentMetricsVisibilityKey.DefaultValueJson);
        Assert.Equal("2", HealthSettings.CoverageDropPoints.DefaultValueJson);
        Assert.Equal("3", HealthSettings.BuildFailureStreak.DefaultValueJson);
        Assert.Equal("[\"release_tag\",\"monthly\"]", ArchiveBookSettings.ChapterCadenceKey.DefaultValueJson);
        Assert.Equal("false", ArchiveBookSettings.IncludeHumanText.DefaultValueJson);
        Assert.Equal("true", ArchiveBookSettings.IncludeCouncilReasons.DefaultValueJson);
        Assert.Equal("[\"new_agent\",\"tool_grant\"]", CouncilSharedSettings.BiggerChangeClassesKey.DefaultValueJson);
        Assert.Equal("\"architect\"", GmtSettings.LessonReviewerKey.DefaultValueJson);
        Assert.Equal("90", HealthSettings.MetricsRawRetentionDays.DefaultValueJson);
    }

    [Fact]
    public void Widening_metrics_visibility_to_peers_needs_approval_but_owner_only_does_not()
    {
        var actor = new SettingActor(Principal.User("test-operator"), SettingRole.Operator);

        var peers = AnalyticsSettings.AgentMetricsVisibilityKey.Evaluate(actor, Json("\"peers\""));
        var owner = AnalyticsSettings.AgentMetricsVisibilityKey.Evaluate(actor, Json("\"owner\""));

        Assert.Equal(SettingWriteOutcome.PendingApproval, peers.Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, owner.Outcome);
    }

    [Fact]
    public void Hive_review_window_rejects_values_outside_0_to_365()
    {
        Assert.NotNull(HiveReviewWindowSettings.GrantReviewDays.CheckValue(Json("366")));
        Assert.Null(HiveReviewWindowSettings.GrantReviewDays.CheckValue(Json("0")));
    }

    [Fact]
    public void Human_text_archive_opt_in_is_held_for_approval()
    {
        var evaluation = ArchiveBookSettings.IncludeHumanText.Evaluate(new SettingActor(Cdax.Core.Principal.User("test-owner"), SettingRole.Owner), Json("true"));

        Assert.Equal(SettingWriteOutcome.PendingApproval, evaluation.Outcome);
    }

    [Fact]
    public void Host_registry_is_unchanged_by_the_module_keys()
    {
        Assert.DoesNotContain(BuiltInSettingRegistries.Host.Definitions, d => d.Name.StartsWith("archive.", StringComparison.Ordinal));
    }

    [Fact]
    public void Health_threshold_defaults_match_the_shipped_settings()
    {
        Assert.Equal(HealthSettings.CoverageDropPoints.Default, HealthThresholds.Defaults.CoverageDropPoints);
        Assert.Equal(HealthSettings.BuildFailureStreak.Default, HealthThresholds.Defaults.BuildFailureStreak);
        Assert.Equal(2, HealthThresholds.Defaults.CoverageDropPoints);
        Assert.Equal(3, HealthThresholds.Defaults.BuildFailureStreak);
    }

    private static System.Text.Json.JsonElement Json(string text) => System.Text.Json.JsonElement.Parse(text);
}
