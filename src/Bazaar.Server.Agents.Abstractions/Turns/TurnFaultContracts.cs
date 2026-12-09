using Bazaar.Server.Agents.Data;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The four places around one step (model, tool or post) where the runner can be killed (doc 06, "Stateless-resume conformance").
/// </summary>
public enum TurnBoundaryPoint
{
    /// <summary>Before the step is written as pending. A kill here leaves no trace of the step.</summary>
    BeforeBegin,

    /// <summary>After the pending row is written, before the action it describes runs.</summary>
    AfterBegin,

    /// <summary>After the action ran, before its result is written. The action may have taken effect, but the row is still pending.</summary>
    BeforeComplete,

    /// <summary>After the step is completed, before the runner does anything else.</summary>
    AfterComplete,
}

/// <summary>One step boundary the runner has reached. <see cref="ToolName"/> is set for a tool step only.</summary>
public sealed record TurnBoundary(Guid TurnId, TurnStepKind Kind, TurnBoundaryPoint Point, bool Idempotent, string? ToolName = null);

/// <summary>
/// An optional seam the runner calls at every step boundary. It is off by default: with none composed the runner calls nothing. The
/// conformance kit (<c>Bazaar.Testing.Kit</c>) composes one that throws <see cref="TurnProcessKilledException"/> at a chosen boundary.
/// No production host composes one.
/// </summary>
public interface ITurnFaultInjector
{
    /// <summary>Called at a boundary. Returning lets the run go on; throwing <see cref="TurnProcessKilledException"/> kills it.</summary>
    ValueTask AtBoundaryAsync(TurnBoundary boundary, CancellationToken cancellationToken);
}

/// <summary>
/// Simulates the process dying. The runner never catches it as a failure: it skips its cleanup (no step is settled, the turn stays
/// running, the lease and the inbox claims are not released), so the store looks as it does after a real kill. Only an
/// <see cref="ITurnFaultInjector"/> throws it.
/// </summary>
public sealed class TurnProcessKilledException(string message) : Exception(message)
{
    /// <summary>The boundary the run was killed at, or null when unknown.</summary>
    public TurnBoundary? Boundary { get; init; }
}
