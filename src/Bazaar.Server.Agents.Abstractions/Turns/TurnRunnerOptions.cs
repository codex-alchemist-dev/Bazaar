using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// Limits and tool settings for <see cref="TurnRunner"/> (doc 06 "Turn loop", "Settings"). The defaults are the shipped values.
/// </summary>
public sealed record TurnRunnerOptions
{
    /// <summary>Most steps one turn may record: model calls, tool calls and the post. Doc 06 setting <c>runtime.turn_step_cap</c>.</summary>
    public int StepCap { get; init; } = 40;

    /// <summary>Most gateway-reported tokens one turn may use. Counted from usage events, cached tokens included.</summary>
    public long TokenCeiling { get; init; } = 200_000;

    /// <summary>
    /// Most UTF-8 bytes one turn's final reply may hold. A longer reply is refused, not truncated, and nothing is posted (doc 06
    /// setting <c>runtime.turn_post_max_bytes</c>). Used when the operator's setting cannot be read.
    /// </summary>
    public int MaxPostBytes { get; init; } = 65_536;

    /// <summary>Longest time one turn may run, measured on the runner's <see cref="TimeProvider"/>.</summary>
    public TimeSpan WallClock { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Longest time one <see cref="HarnessProfile.Freehand"/> turn may run (doc 06 "Harness profiles", item 5; owner card 2026-12-18:
    /// 2 hours). A <see cref="HarnessProfile.Guided"/> turn keeps <see cref="WallClock"/>.
    /// </summary>
    public TimeSpan FreehandWallClock { get; init; } = TimeSpan.FromHours(2);

    /// <summary>
    /// The runaway floor of steps for one <see cref="HarnessProfile.Freehand"/> turn (doc 06 "Harness profiles", item 5: 200). A freehand
    /// turn has no per-turn token ceiling: the agent's token quota is its budget.
    /// </summary>
    public int FreehandStepCap { get; init; } = 200;

    /// <summary>How long a claimed lease lasts. The runner renews it before every model and tool call.</summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Tool names whose calls may run again after a crash. Every other tool is non-idempotent, so an in-flight call is
    /// recorded as unknown and the model is told (doc 06, "Concurrency and recovery").
    /// </summary>
    public IReadOnlyCollection<string> IdempotentTools { get; init; } = [];

    /// <summary>Tool names that are registered as concurrency-safe (doc 17, tool-result pipeline). Every other tool runs alone, in order.</summary>
    public IReadOnlyCollection<string> ConcurrencySafeTools { get; init; } = [];

    /// <summary>
    /// Whether a one-line meter (step, context size, turn tokens, quota left, elapsed and remaining time) follows each step's last tool result
    /// (doc 06 "Harness profiles", item 1). Default true. Host configuration <c>Bazaar:AgentTurns:Meter</c>.
    /// </summary>
    public bool Meter { get; init; } = true;

    /// <summary>Spill, parallelism, nudge and compaction numbers for the tool-result pipeline.</summary>
    public ToolResultPipelineOptions ToolResults { get; init; } = new();

    /// <summary>
    /// The full tool catalogue. A run offers the model only the tools its <see cref="TurnRunRequest.ToolAllowlist"/> names.
    /// </summary>
    public IReadOnlyList<ModelToolDefinition> ToolCatalogue { get; init; } = [];

    /// <summary>Throws if a value cannot run a turn.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(StepCap, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxPostBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(TokenCeiling, 1L);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(WallClock, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(FreehandStepCap, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(FreehandWallClock, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(LeaseDuration, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(IdempotentTools);
        ArgumentNullException.ThrowIfNull(ToolCatalogue);
        ArgumentNullException.ThrowIfNull(ConcurrencySafeTools);
        ArgumentNullException.ThrowIfNull(ToolResults);
        ToolResults.Validate();
        foreach (var name in IdempotentTools)
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
        foreach (var tool in ToolCatalogue)
            ArgumentException.ThrowIfNullOrWhiteSpace(tool.Name);
    }
}
