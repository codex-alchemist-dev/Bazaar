namespace Bazaar.Server.Agents.Data;

/// <summary>Durable access to <c>turn</c> (doc 06, "Turn loop").</summary>
public interface ITurnStore
{
    /// <summary>Starts a turn in <see cref="TurnStatus.Running"/>. Returns its id.</summary>
    Task<Guid> StartAsync(TurnStart turn, CancellationToken ct = default);

    /// <summary>Ends a running turn with a final status. Returns false if the turn had already ended.</summary>
    Task<bool> EndAsync(Guid turnId, TurnStatus status, CancellationToken ct = default);

    /// <summary>Stores the context manifest of a running turn. The runner calls this once the context is assembled. Returns false if the turn has ended.</summary>
    Task<bool> SetContextManifestAsync(Guid turnId, string manifestJson, CancellationToken ct = default);

    /// <summary>One turn's row, or null when there is no such turn.</summary>
    Task<TurnRecord?> GetAsync(Guid turnId, CancellationToken ct = default);

    /// <summary>Turns still marked running for an agent. Crash recovery reads these (doc 06).</summary>
    Task<IReadOnlyList<TurnRecord>> ListRunningAsync(Guid agentId, CancellationToken ct = default);
}
