using Bazaar.Server.WorkLife;
using Cdax.Settings;

namespace Bazaar.Server.WorkLife.Scheduler.Tests;

public sealed class WorkLifeSettingsTests
{
    [Fact]
    public void Every_schedule_key_of_doc_09_is_registered_with_its_default()
    {
        var names = WorkLifeSettings.All.Select(k => k.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(
            [
                "schedule.break_after_tokens", "schedule.cache_ttl_1h", "schedule.calendar_availability_kinds", "schedule.cover_assignment",
                "schedule.cover_notice_hours", "schedule.default_curfew", "schedule.default_shift", "schedule.emergency_bypasses_break",
                "schedule.emergency_bypasses_curfew", "schedule.owner_dm_wakes_in_curfew", "schedule.quota_reset_tz",
                "schedule.shift_cost_bar_pct", "schedule.vacation_grant",
            ],
            names);
        Assert.Equal(0, WorkLifeSettings.BreakAfterTokens.Default);
        Assert.True(WorkLifeSettings.OwnerDmWakesInCurfew.Default);
        Assert.Equal(4, WorkLifeSettings.CoverNoticeHours.Default);
        Assert.Equal(20, WorkLifeSettings.ShiftCostBarPct.Default);
        Assert.Equal("UTC", WorkLifeSettings.QuotaResetTz.Default);
        Assert.Equal(VacationGrant.OwnerOrAgentRequest, WorkLifeSettings.VacationGrantKey.Default);
    }

    [Fact]
    public void The_default_shift_and_curfew_parse()
    {
        var shift = ScheduleJsonCodec.ParseShift(WorkLifeSettings.DefaultShift.Default);
        var curfew = ScheduleJsonCodec.ParseCurfew(WorkLifeSettings.DefaultCurfew.Default);

        Assert.Equal(5, shift.Days.Count);
        Assert.NotNull(curfew);
    }

    [Fact]
    public void The_contribution_hands_the_registry_every_key()
    {
        Assert.Same(WorkLifeSettings.All, new WorkLifeSettingContribution().Settings);
    }

    [Theory]
    [InlineData("""{"days":"Mon-Fri","start":"09:00","end":"17:00","tz":"Nowhere/Land"}""")]
    [InlineData("""{"days":"Funday","start":"09:00","end":"17:00"}""")]
    public void A_bad_default_shift_is_rejected(string json)
    {
        var result = WorkLifeSettings.DefaultShift.CheckValue(System.Text.Json.JsonElement.Parse(System.Text.Json.JsonSerializer.Serialize(json)));

        Assert.NotNull(result);
    }

    [Fact]
    public void Emergency_bypass_changes_need_owner_approval()
    {
        Assert.Equal(ApprovalTier.Tier2, WorkLifeSettings.EmergencyBypassesCurfew.ApprovalTier);
        Assert.Equal(ApprovalTier.Tier2, WorkLifeSettings.EmergencyBypassesBreak.ApprovalTier);
    }
}
