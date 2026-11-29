namespace Bazaar.Server.Agents.Data;

/// <summary>
/// Durable access to <c>turn_step</c>. A step is written as pending before the action it describes, then completed
/// in place. Recovery marks an unfinished step abandoned (safe to re-issue) or unknown (the model is told).
/// </summary>
public interface ITurnStepStore
{
    /// <summary>Writes a pending step with the next step number for the turn. Returns that number.</summary>
    Task<int> BeginAsync(Guid turnId, TurnStepKind kind, string requestHash, bool idempotent = false, CancellationToken ct = default);

    /// <summary>Completes a pending step with its response. Returns false if the step is not pending.</summary>
    Task<bool> CompleteAsync(Guid turnId, int n, string responseJson, CancellationToken ct = default);

    /// <summary>Marks a pending step abandoned or unknown. Returns false if the step is not pending.</summary>
    Task<bool> MarkUnfinishedAsync(Guid turnId, int n, TurnStepStatus status, CancellationToken ct = default);

    /// <summary>
    /// The response of a completed model step with this request hash, taken from an abandoned turn of the same agent
    /// (doc 06, "Concurrency and recovery"). Returns null when no such step exists.
    /// </summary>
    Task<string?> FindAbandonedModelResponseAsync(Guid agentId, string requestHash, CancellationToken ct = default);

    /// <summary>
    /// The newest tool step with this request hash in an abandoned turn of the same agent (doc 06, "Concurrency and recovery").
    /// Returns null when no such step exists.
    /// </summary>
    Task<TurnStepRecord?> FindAbandonedToolStepAsync(Guid agentId, string requestHash, CancellationToken ct = default);

    /// <summary>All steps of a turn in step order.</summary>
    Task<IReadOnlyList<TurnStepRecord>> ListAsync(Guid turnId, CancellationToken ct = default);
}
