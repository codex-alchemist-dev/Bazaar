namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// Numbers for the tool-result pipeline (doc 17, "Tool-result pipeline", PROPOSED): parallel read-only tools, the advisory repeat
/// nudge, and history compaction with one overflow retry. Operator settings: <c>Coding:Harness:ToolResults:MaxParallel</c> and
/// <c>Coding:Harness:Compaction:*</c>. The spill cap (<c>Coding:Harness:ToolResults:InlineCapBytes</c>) belongs to the coding runner.
/// The numbers are starting values, to be set by measurement.
/// </summary>
public sealed record ToolResultPipelineOptions
{
    /// <summary>Most concurrency-safe calls run at once in one model step. A value of 1 turns parallelism off.</summary>
    public int MaxParallel { get; init; } = 10;

    /// <summary>
    /// The identical call in a row (same tool, same arguments) whose result carries the repeat reminder. The hard guard
    /// (<c>runtime.guard.repeat_tool_call</c>, 3) is separate and cannot be turned off. 0 turns the reminder off.
    /// </summary>
    public int RepeatNudgeAt { get; init; } = 2;

    /// <summary>The context window <c>W</c> of the model, in tokens, used for the compaction trigger.</summary>
    public int ContextWindowTokens { get; init; } = 200_000;

    /// <summary>The output allowance <c>O</c> reserved out of the window, in tokens.</summary>
    public int ReservedOutputTokens { get; init; } = 8_192;

    /// <summary>The fixed safety margin in the trigger <c>W - O - margin</c>, in tokens.</summary>
    public int SafetyMarginTokens { get; init; } = 64_000;

    /// <summary>The share of the window at which compaction starts (0.80).</summary>
    public double TriggerFraction { get; init; } = 0.80;

    /// <summary>The share of the history, from the newest end, that compaction keeps verbatim (0.16).</summary>
    public double KeepRecentFraction { get; init; } = 0.16;

    /// <summary>Compaction starts when the prompt reaches the smaller of <c>TriggerFraction * W</c> and <c>W - O - margin</c>.</summary>
    public int TriggerTokens =>
        (int)Math.Max(1, Math.Min(TriggerFraction * ContextWindowTokens, (long)ContextWindowTokens - ReservedOutputTokens - SafetyMarginTokens));

    /// <summary>Throws when a value cannot work.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxParallel, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(RepeatNudgeAt);
        ArgumentOutOfRangeException.ThrowIfLessThan(ContextWindowTokens, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(ReservedOutputTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(SafetyMarginTokens);
        if (TriggerFraction is <= 0 or > 1 || double.IsNaN(TriggerFraction))
            throw new ArgumentOutOfRangeException(nameof(TriggerFraction), TriggerFraction, "Must be above 0 and at most 1.");
        if (KeepRecentFraction is < 0 or >= 1 || double.IsNaN(KeepRecentFraction))
            throw new ArgumentOutOfRangeException(nameof(KeepRecentFraction), KeepRecentFraction, "Must be at least 0 and below 1.");
    }
}

/// <summary>Stable failure codes the runner reacts to.</summary>
public static class ModelFailureCodes
{
    /// <summary>A gateway <c>ModelEvent.Failure</c> code: the prompt did not fit the model's context window.</summary>
    public const string ContextOverflow = "context_overflow";
}
