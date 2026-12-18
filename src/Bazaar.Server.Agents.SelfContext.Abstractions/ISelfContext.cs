using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Agents.SelfContext;

/// <summary>
/// The turn runner's port to the editable working context (docs/design/06, "Harness profiles" item 4). The runner asks the host for one
/// <see cref="ISelfContextTurn"/> per turn; the host answers null when the agent has no context tools or the feature is off, and the
/// runner then behaves exactly as before.
/// </summary>
public interface ISelfContextHost
{
    /// <summary>Starts the working context of one turn, or returns null when this turn has none.</summary>
    ISelfContextTurn? Begin(SelfContextStart start);
}

/// <summary>What the host needs to know about a turn when it starts.</summary>
/// <param name="AgentId">The agent the turn runs for.</param>
/// <param name="SessionId">The agent's session; its taint is read from here and never lowered.</param>
/// <param name="TurnId">The turn.</param>
/// <param name="Freehand">Whether the agent runs the <c>freehand</c> profile (doc 06 "Harness profiles" item 4: the working context is freehand only).</param>
/// <param name="ToolAllowlist">The tools the turn may call. The context is kept only when it names the context tools.</param>
/// <param name="Protected">Messages the agent must not change or drop: the System section, Inbox and permission snapshot of the first context. Compared by role and text.</param>
public sealed record SelfContextStart(
    Guid AgentId,
    Guid SessionId,
    Guid TurnId,
    bool Freehand,
    IReadOnlyList<string> ToolAllowlist,
    IReadOnlyList<ModelMessage> Protected);

/// <summary>The working context of one running turn. The runner calls it from the turn's single loop; the tools call it from the dispatcher.</summary>
public interface ISelfContextTurn
{
    /// <summary>Records the history the model just saw, after the step's tool results of the step before it. Called once per model call that asks for tools.</summary>
    Task RecordAsync(IReadOnlyList<ModelMessage> messages, CancellationToken ct);

    /// <summary>The agent's accepted replacement of the last recorded history, taken once; null when the agent changed nothing since the last call.</summary>
    IReadOnlyList<ModelMessage>? TakeReplacement();

    /// <summary>The turn is over. The final copy is mirrored to the agent's working note and the turn's live entry is dropped.</summary>
    Task EndAsync(CancellationToken ct);
}
