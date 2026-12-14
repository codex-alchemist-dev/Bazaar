using System.Collections.Immutable;

namespace Bazaar.Server.Agents.Turns.Tools;

/// <summary>
/// Operator choices for the dispatcher (doc 06 settings). The defaults are the most protective: no tool is open to a
/// reader turn until an operator names it.
/// </summary>
public sealed record ToolDispatcherOptions
{
    /// <summary>The shipped default: every tool is refused in a reader turn.</summary>
    public static ToolDispatcherOptions Default { get; } = new();

    /// <summary>The configuration section the host binds these options from.</summary>
    public const string SectionName = "Bazaar:AgentTurns:Tools";

    /// <summary>
    /// The longest one tool call may run. A call that passes it is abandoned (the tool is cancelled, and the dispatcher stops waiting even
    /// if the tool ignores the cancellation), the agent gets a fixed failure result and the audit record names the timeout, so one hung tool
    /// never holds a turn slot until the turn's wall clock check. Default 5 minutes. <see cref="Timeout.InfiniteTimeSpan"/> switches it off.
    /// </summary>
    public TimeSpan ToolCallTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Tools a reader turn may call. Each must also be a read tool in the policy registry, or the policy refuses it.</summary>
    public IReadOnlySet<string> ReaderReadOnlyTools { get; init; } = ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);
}
