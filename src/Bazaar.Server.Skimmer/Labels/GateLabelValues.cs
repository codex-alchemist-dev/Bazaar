namespace Bazaar.Server.Skimmer.Labels;

/// <summary>
/// Label and source values for <c>gate_labels</c> (doc 13, "Measurement" and "Feedback"). The source values mirror the
/// CHECK constraint in migration 0016. The flag labels are the closed set an agent flag may write.
/// </summary>
public static class GateLabelValues
{
    /// <summary>Should have woken, was deferred, and was attended after 60 minutes or never (a miss).</summary>
    public const string Missed = "missed";

    /// <summary>Should have deferred, was woken (a false wake).</summary>
    public const string FalseWake = "false_wake";

    /// <summary>Owner review or outcome: the agent should have been woken for this message (right or wrong decision alike).</summary>
    public const string ShouldWake = "should_wake";

    /// <summary>Owner review or outcome: the message should have waited in the digest.</summary>
    public const string ShouldDefer = "should_defer";

    /// <summary>Whether a label value says the agent should have been woken: <see cref="Missed"/> and <see cref="ShouldWake"/> do, <see cref="FalseWake"/> and <see cref="ShouldDefer"/> do not. Null for any other text.</summary>
    public static bool? ShouldWakeOf(string label) => label switch
    {
        Missed or ShouldWake => true,
        FalseWake or ShouldDefer => false,
        _ => null,
    };

    /// <summary>Source for labels written by an agent flag tool.</summary>
    public const string SourceAgentFlag = "agent_flag";

    /// <summary>Source for labels written during owner review of the offline set.</summary>
    public const string SourceOwnerReview = "owner_review";

    /// <summary>Source for labels derived from outcomes (the agent replied to or acted on the message in the window).</summary>
    public const string SourceOutcome = "outcome";

    /// <summary>The labels an agent flag may write.</summary>
    public static IReadOnlySet<string> FlagLabels { get; } = new HashSet<string>(StringComparer.Ordinal) { Missed, FalseWake };
}
