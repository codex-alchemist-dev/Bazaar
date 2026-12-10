namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// Settings for the agent wake loop, bound from the <c>Bazaar:AgentTurns:Scheduler</c> section. The loop is on by default
/// (overnight plan item 41; doc 06, "Wake loop"): a fresh company wakes agents on a card or a mention with no flag flipped.
/// The default-on path is guarded: it never wakes while the kill switch is engaged, the loop guard is always asked, and a host
/// that cannot run a turn (no model gateway, no guard) stays idle with a logged reason instead of failing. An operator turns
/// the loop off with <c>Enabled=false</c>. Routes and tool grants are per agent (each agent's Soul
/// and model policy, doc 05), so this section holds only the loop's own limits and never names a route or a tool.
/// </summary>
public sealed class AgentSchedulerOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:AgentTurns:Scheduler";

    /// <summary>The smallest poll interval accepted. Shorter intervals only add database load.</summary>
    private static readonly TimeSpan _minimumPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>Whether the wake loop runs. On by default. Switching it off is the only way to disable wakes besides the kill switch.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How long the loop waits between passes.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Most agents one pass considers. Agents beyond this wait for a later pass.</summary>
    public int MaxAgentsPerPass { get; set; } = 20;

    /// <summary>Most turns running at once across all agents in one pass.</summary>
    public int MaxConcurrentTurns { get; set; } = 4;

    /// <summary>Most due inbox items one turn takes.</summary>
    public int MaxItemsPerTurn { get; set; } = 10;

    /// <summary>
    /// How long an agent the loop guard tripped is left alone before the guard is asked about it again. Zero asks on every pass.
    /// </summary>
    public TimeSpan GuardTripBackoff { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The first wait after a turn ended in a gateway failure (the model provider could not answer). Each further failure in a row
    /// doubles it, up to <see cref="FailedTurnBackoffMax"/>, so a down provider is not asked every pass. A turn that ends with a final
    /// message resets it. Zero switches the backoff off. An operator setting (doc 06 and 09 are silent on this wait).
    /// </summary>
    public TimeSpan FailedTurnBackoff { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The longest wait after repeated gateway failures.</summary>
    public TimeSpan FailedTurnBackoffMax { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Random spread of each wait, as a fraction of it (0.2 is plus or minus 20 percent, never above the maximum). Zero is exact.</summary>
    public double FailedTurnBackoffJitter { get; set; } = 0.2;

    /// <summary>The prefix of the turn holder name; the holder is <c>{HolderPrefix}:{agentId}:{sessionId}</c>, one per turn.</summary>
    public string HolderPrefix { get; set; } = "wake";

    /// <summary>Checks the limits. Throws on the first problem.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A limit, the poll interval or the guard backoff is out of range.</exception>
    /// <exception cref="ArgumentException">The holder prefix is blank.</exception>
    public void Validate()
    {
        if (PollInterval < _minimumPollInterval)
            throw new ArgumentOutOfRangeException(nameof(PollInterval), PollInterval, "Poll interval must be at least 100 ms.");
        ArgumentOutOfRangeException.ThrowIfLessThan(GuardTripBackoff, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(FailedTurnBackoff, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(FailedTurnBackoffMax, FailedTurnBackoff);
        ArgumentOutOfRangeException.ThrowIfLessThan(FailedTurnBackoffJitter, 0.0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(FailedTurnBackoffJitter, 1.0);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxAgentsPerPass, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxConcurrentTurns, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxItemsPerTurn, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(HolderPrefix, nameof(HolderPrefix));

    }
}
