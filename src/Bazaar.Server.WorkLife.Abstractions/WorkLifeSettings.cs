using Cdax.Settings;

namespace Bazaar.Server.WorkLife;

/// <summary>Who may grant an agent a vacation (<c>schedule.vacation_grant</c>, doc 09 settings table). Wire form is snake_case.</summary>
public enum VacationGrant
{
    /// <summary>Only the owner grants a vacation.</summary>
    Owner,

    /// <summary>The owner, or an agent that requests one in its GC. The shipped default.</summary>
    OwnerOrAgentRequest,
}

/// <summary>How a cover is chosen for an unavailable agent (<c>schedule.cover_assignment</c>). Wire form is snake_case.</summary>
public enum CoverAssignment
{
    /// <summary>Pairs are chosen by specialty and shift overlap. The shipped default.</summary>
    Auto,

    /// <summary>The owner chooses each cover.</summary>
    OwnerChosen,
}

/// <summary>
/// The <c>schedule.*</c> keys of docs/design/09 ("Settings"), registered with the settings registry. Defaults match the doc.
/// The shift and curfew defaults are what a newly hired agent starts with; the others are read by the pieces of the simulation that
/// land later (doc 09 work packages 5 to 11) and are registered now so the operator sees them and every change is audited.
/// </summary>
public static class WorkLifeSettings
{
    // Bazaar registers these levels in BazaarSettingScopes; scope equality is by name, so the parsed values are the registered ones.
    private static readonly SettingScope _agentScope = SettingScope.Parse("agent");
    private static readonly SettingScope _projectScope = SettingScope.Parse("project");

    /// <summary>The shift a new agent starts with, as one shift object. An optional <c>tz</c> member names the zone; without it the company's zone applies.</summary>
    public static readonly SettingKey<string> DefaultShift = new(
        "schedule.default_shift", "{\"days\":\"Mon-Fri\",\"start\":\"09:00\",\"end\":\"17:00\"}", SettingScope.Install, SettingRole.Operator,
        "The shift a new agent starts with, for example {\"days\":\"Mon-Fri\",\"start\":\"09:00\",\"end\":\"17:00\"}. An optional \"tz\" names an IANA zone; otherwise the company's zone is used.",
        validate: CheckShift);

    /// <summary>The curfew a new agent starts with, in the agent's zone.</summary>
    public static readonly SettingKey<string> DefaultCurfew = new(
        "schedule.default_curfew", "{\"start\":\"23:00\",\"end\":\"07:00\"}", SettingScope.Install, SettingRole.Operator,
        "The curfew a new agent starts with, in the agent's zone, for example {\"start\":\"23:00\",\"end\":\"07:00\"}. An empty object means no curfew.",
        validate: CheckCurfew);

    /// <summary>Rolling-window tokens after which an agent takes a break. 0 turns token-driven breaks off.</summary>
    public static readonly SettingKey<int> BreakAfterTokens = new(
        "schedule.break_after_tokens", 0, _agentScope, SettingRole.Owner,
        "Tokens in the rolling window after which an agent takes a break. 0 means token-driven breaks are off.",
        validate: v => v < 0 ? "must be 0 (off) or more" : null);

    /// <summary>Whether an owner DM wakes an agent in curfew.</summary>
    public static readonly SettingKey<bool> OwnerDmWakesInCurfew = new(
        "schedule.owner_dm_wakes_in_curfew", true, _agentScope, SettingRole.Owner,
        "Whether a DM from the owner wakes an agent that is in curfew. Other messages wait for the next shift.");

    /// <summary>Whether an owner interrupt tagged emergency bypasses curfew.</summary>
    public static readonly SettingKey<bool> EmergencyBypassesCurfew = new(
        "schedule.emergency_bypasses_curfew", true, SettingScope.Install, SettingRole.Operator,
        "Whether an owner interrupt tagged emergency bypasses curfew. It never clears a provider limit.",
        ApprovalTier.Tier2);

    /// <summary>Whether an owner interrupt tagged emergency bypasses a break.</summary>
    public static readonly SettingKey<bool> EmergencyBypassesBreak = new(
        "schedule.emergency_bypasses_break", true, SettingScope.Install, SettingRole.Operator,
        "Whether an owner interrupt tagged emergency bypasses a break. It never clears a provider limit.",
        ApprovalTier.Tier2);

    /// <summary>Who may grant a vacation.</summary>
    public static readonly SettingKey<VacationGrant> VacationGrantKey = new(
        "schedule.vacation_grant", VacationGrant.OwnerOrAgentRequest, SettingScope.Install, SettingRole.Operator,
        "Who may grant an agent a vacation: the owner, or the owner and an agent that asks in its GC (the default).");

    /// <summary>How a cover is chosen.</summary>
    public static readonly SettingKey<CoverAssignment> CoverAssignmentKey = new(
        "schedule.cover_assignment", CoverAssignment.Auto, _projectScope, SettingRole.Owner,
        "How a cover is chosen for an unavailable agent: automatically by specialty and shift overlap (the default), or by the owner.");

    /// <summary>Hours a queued item waits with no cover before a notice goes to the General Bazaar GC.</summary>
    public static readonly SettingKey<int> CoverNoticeHours = new(
        "schedule.cover_notice_hours", 4, SettingScope.Install, SettingRole.Operator,
        "Hours an item for an unavailable agent waits with no cover before a notice goes to the General Bazaar GC.",
        validate: v => v < 0 ? "must be 0 or more" : null);

    /// <summary>Whether the agent's prompt cache uses the one-hour write.</summary>
    public static readonly SettingKey<bool> CacheTtl1h = new(
        "schedule.cache_ttl_1h", false, _agentScope, SettingRole.Owner,
        "Whether the agent's prompt cache uses the one-hour write (it costs more per write, doc 05).");

    /// <summary>Extra calendar event kinds that change availability, besides events flagged <c>affects_availability</c>.</summary>
    public static readonly SettingKey<IReadOnlyList<string>> CalendarAvailabilityKinds = new(
        "schedule.calendar_availability_kinds", [], SettingScope.Install, SettingRole.Operator,
        "Calendar event kinds that change availability in addition to events flagged as affecting it. Empty means flagged events only.");

    /// <summary>The IANA zone free-lane quota resets are tracked in.</summary>
    public static readonly SettingKey<string> QuotaResetTz = new(
        "schedule.quota_reset_tz", "UTC", SettingScope.Install, SettingRole.Operator,
        "The IANA time zone that free-lane quota resets are tracked in.",
        validate: CheckZone);

    /// <summary>The cost reduction a shift arm must show before shifts count as a cost control.</summary>
    public static readonly SettingKey<int> ShiftCostBarPct = new(
        "schedule.shift_cost_bar_pct", 20, SettingScope.Install, SettingRole.Operator,
        "The percent drop in cost per accepted item a shift arm must show before shifts count as a cost control.",
        validate: v => v is < 0 or > 100 ? "must be between 0 and 100" : null);

    /// <summary>Every <c>schedule.*</c> key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        DefaultShift, DefaultCurfew, BreakAfterTokens, OwnerDmWakesInCurfew, EmergencyBypassesCurfew, EmergencyBypassesBreak,
        VacationGrantKey, CoverAssignmentKey, CoverNoticeHours, CacheTtl1h, CalendarAvailabilityKinds, QuotaResetTz, ShiftCostBarPct,
    ];

    private static string? CheckShift(string json)
    {
        try
        {
            ScheduleJsonCodec.ParseShift(json);
            return ScheduleJsonCodec.ReadTz(json) is { } tz ? CheckZone(tz) : null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    private static string? CheckCurfew(string json)
    {
        try
        {
            ScheduleJsonCodec.ParseCurfew(json);
            return null;
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }
    }

    private static string? CheckZone(string zone)
    {
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(zone);
            return null;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return $"'{zone}' is not a known IANA time zone on this machine";
        }
    }
}

/// <summary>The Work-Life Simulation's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class WorkLifeSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => WorkLifeSettings.All;
}
