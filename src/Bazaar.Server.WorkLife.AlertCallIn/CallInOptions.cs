namespace Bazaar.Server.WorkLife.AlertCallIn;

/// <summary>
/// Red-alert call-in settings (docs/design/09, "Red-alert call-in" [PROPOSED, owner 2026-12-12]). The three keys of the doc are prose
/// only until registered with the settings table (docs-settings-keys gate), so they are read from configuration section
/// <c>Bazaar:WorkLife:AlertCallIn</c>. Off by default.
/// </summary>
public sealed class CallInOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Bazaar:WorkLife:AlertCallIn";

    /// <summary>Whether the module acts. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Repeats of one red alert (the first line counts) that trigger a call-in; doc key <c>schedule.red_alert_callin_repeats</c>. Default 3.</summary>
    public int Repeats { get; set; } = 3;

    /// <summary>Window in minutes the repeats must fall in; doc key <c>schedule.red_alert_callin_window_min</c>. Default 60.</summary>
    public int WindowMinutes { get; set; } = 60;

    /// <summary>Agents called in per alert; doc key <c>schedule.red_alert_callin_max_agents</c>. Default 1 (the primary, else its cover).</summary>
    public int MaxAgents { get; set; } = 1;

    /// <summary>
    /// Seconds after the first call-in before one further call-in to the other agent (the cover when the first went to the primary, the primary when the first went to its cover),
    /// when the alert is still Open. Default 3600; 0 turns the second call-in off. At most two call-ins per alert (doc 09).
    /// </summary>
    public int SecondCallInAfterSeconds { get; set; } = 3600;

    /// <summary>Tier key that counts. Doc: red only.</summary>
    public string TierKey { get; set; } = "red";

    /// <summary>How often the pass runs, in seconds. Default 30.</summary>
    public int PassIntervalSeconds { get; set; } = 30;

    /// <summary>Alert kind prefixes that never call anyone in: loop-guard trips go to the Psych Ward, an agent's own wake-cap trip never wakes it (doc 09).</summary>
    public List<string> ExcludedKindPrefixes { get; set; } = ["loop_guard", "loopguard", "wake_cap", "agent.wake_cap"];

    /// <summary>Throws when a value is out of range.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Repeats, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(WindowMinutes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxAgents, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(PassIntervalSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(SecondCallInAfterSeconds, 0);
        ArgumentException.ThrowIfNullOrWhiteSpace(TierKey);
    }
}
