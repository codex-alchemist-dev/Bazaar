using System.Xml;
using Cdax.Settings;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// The RyuseiFuda <c>ryusei.*</c> settings from doc 38 (Settings table). The host adds <see cref="All"/> to its settings
/// registry through <see cref="RyuseiSettingContribution"/>. Each default is the shipped value in <see cref="RyuseiDefaults"/>.
/// Each floor the doc names is a validator, so a value that loosens it is refused on write and on read.
/// <para>
/// <c>ryusei.ping_mode_default</c> is not registered. Its doc default depends on whether a GC is given ("attach when a GC is
/// given, else none"), which one key default cannot express. It waits for the owner's call.
/// </para>
/// </summary>
public static class RyuseiSettings
{
    // Bazaar registers the project level in BazaarSettingScopes; scope equality is by name.
    private static readonly SettingScope _projectScope = SettingScope.Parse("project");

    private static readonly TimeSpan _oneMinute = TimeSpan.FromMinutes(1);

    /// <summary>ryusei.min_interval, an ISO duration. Floor PT1M, the hard floor of an interval.</summary>
    public static readonly SettingKey<string> MinInterval = new(
        "ryusei.min_interval", XmlConvert.ToString(RyuseiDefaults.MinInterval), SettingScope.Install, SettingRole.Operator,
        "The shortest gap an interval trigger may repeat, as an ISO duration such as PT5M. Never below PT1M.",
        validate: ValidateMinInterval);

    /// <summary>ryusei.max_triggers_per_agent: active and paused triggers per target agent.</summary>
    public static readonly SettingKey<int> MaxTriggersPerAgent = new(
        "ryusei.max_triggers_per_agent", RyuseiDefaults.MaxTriggersPerAgent, SettingScope.Install, SettingRole.Operator,
        "Most active and paused triggers one agent may hold. Creation past it is refused.", validate: AtLeast(1));

    /// <summary>ryusei.max_fires_per_day: woke fires per trigger in any 24 hours.</summary>
    public static readonly SettingKey<int> MaxFiresPerDay = new(
        "ryusei.max_fires_per_day", RyuseiDefaults.MaxFiresPerDay, SettingScope.Install, SettingRole.Operator,
        "Most woke fires one trigger may make in 24 hours. Past it the fire is refused and the trigger pauses.", validate: AtLeast(1));

    /// <summary>ryusei.max_chain_depth, 1 to 3. Raising it past the shipped value needs owner approval.</summary>
    public static readonly SettingKey<int> MaxChainDepth = new(
        "ryusei.max_chain_depth", RyuseiDefaults.MaxChainDepth, SettingScope.Install, SettingRole.Operator,
        "How deep a trigger chain may go, 1 to 3. A trigger created from a triggered turn adds one level.",
        ApprovalTier.Tier2, validate: Between(1, 3), requiresApprovalFor: value => value > RyuseiDefaults.MaxChainDepth);

    /// <summary>ryusei.cooldown_seconds: the gap a trigger keeps between wakes, 10 to 3600.</summary>
    public static readonly SettingKey<int> CooldownSeconds = new(
        "ryusei.cooldown_seconds", RyuseiDefaults.CooldownSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds a trigger waits between two fires. The floor is 10.", validate: Between(RyuseiDefaults.CooldownFloorSeconds, 3600));

    /// <summary>ryusei.auto_pause_after: consecutive refusals before a trigger pauses, 1 to 20.</summary>
    public static readonly SettingKey<int> AutoPauseAfter = new(
        "ryusei.auto_pause_after", RyuseiDefaults.AutoPauseAfter, SettingScope.Install, SettingRole.Operator,
        "Consecutive refused fires before a trigger pauses and the owner is told, 1 to 20.", validate: Between(1, 20));

    /// <summary>ryusei.max_ping_fanout, 1 to 8. Raising it past the shipped value needs owner approval.</summary>
    public static readonly SettingKey<int> MaxPingFanout = new(
        "ryusei.max_ping_fanout", RyuseiDefaults.MaxPingFanout, SettingScope.Install, SettingRole.Operator,
        "Most agents one ping may name, 1 to 8.",
        ApprovalTier.Tier2, validate: Between(1, 8), requiresApprovalFor: value => value > RyuseiDefaults.MaxPingFanout);

    /// <summary>ryusei.coworker_triggers: whether an agent may create a trigger for a coworker in the same project.</summary>
    public static readonly SettingKey<RyuseiCoworkerTriggers> CoworkerTriggers = new(
        "ryusei.coworker_triggers", RyuseiCoworkerTriggers.Allowed, _projectScope, SettingRole.Owner,
        "Whether an agent may schedule a trigger for a coworker in its project: allowed, ask_first or off.");

    /// <summary>ryusei.bypass_curfew: whether triggers may wake an agent during its curfew. Owner approval to turn on.</summary>
    public static readonly SettingKey<bool> BypassCurfew = new(
        "ryusei.bypass_curfew", false, SettingScope.Install, SettingRole.Operator,
        "Whether triggers may wake an agent inside its work-life curfew. Off by default.", ApprovalTier.Tier2);

    /// <summary>ryusei.poll_seconds: how often the watcher poll runs, floor 10.</summary>
    public static readonly SettingKey<int> PollSeconds = new(
        "ryusei.poll_seconds", 60, SettingScope.Install, SettingRole.Operator,
        "Seconds between watcher polls. The floor is 10.", validate: AtLeast(10));

    /// <summary>ryusei.debounce_seconds: how long an event must stay quiet before a watcher fires.</summary>
    public static readonly SettingKey<int> DebounceSeconds = new(
        "ryusei.debounce_seconds", 30, SettingScope.Install, SettingRole.Operator,
        "Seconds a watcher waits after a matching event before it fires. Zero fires at once.", validate: AtLeast(0));

    /// <summary>Every registered <c>ryusei.*</c> key, in doc 38's table order.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        MinInterval, MaxTriggersPerAgent, MaxFiresPerDay, MaxChainDepth, CooldownSeconds, AutoPauseAfter, MaxPingFanout,
        CoworkerTriggers, BypassCurfew, PollSeconds, DebounceSeconds,
    ];

    /// <summary>
    /// Reads an ISO duration as <c>XmlConvert</c> does (PT5M, PT1H30M). Returns false for text that is not one, including
    /// the years and months form, which has no fixed length.
    /// </summary>
    internal static bool TryParseIsoDuration(string text, out TimeSpan value)
    {
        try
        {
            value = XmlConvert.ToTimeSpan(text);
            return true;
        }
        catch (FormatException)
        {
            value = default;
            return false;
        }
        catch (OverflowException)
        {
            value = default;
            return false;
        }
    }

    private static string? ValidateMinInterval(string text) =>
        !TryParseIsoDuration(text, out var value)
            ? $"must be an ISO duration such as PT5M; got '{text}'."
            : value < _oneMinute
                ? $"must be at least PT1M; got {text}. A shorter gap would loosen the hard floor."
                : null;

    private static Func<int, string?> AtLeast(int min) =>
        value => value >= min ? null : $"must be at least {min}; got {value}.";

    private static Func<int, string?> Between(int min, int max) =>
        value => value >= min && value <= max ? null : $"must be from {min} to {max}; got {value}.";
}

/// <summary>The RyuseiFuda schedule module's contribution to the settings registry.</summary>
public sealed class RyuseiSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => RyuseiSettings.All;
}
