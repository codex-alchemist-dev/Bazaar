namespace Bazaar.Server.Agents.Data;

/// <summary>
/// The per-agent lease (doc 06, "Concurrency and recovery"): one row per agent, so at most one active turn.
/// Expiry is compared with the database clock. A lease is taken only when free or expired.
/// </summary>
public interface ILeaseStore
{
    /// <summary>Takes the lease if it is free or expired. Returns false while another holder's lease is live.</summary>
    Task<bool> TryAcquireAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default);

    /// <summary>Extends a live lease held by <paramref name="holder"/>. Returns false if the lease expired or moved.</summary>
    Task<bool> RenewAsync(Guid agentId, string holder, TimeSpan duration, CancellationToken ct = default);

    /// <summary>Releases the lease if <paramref name="holder"/> still holds it.</summary>
    Task<bool> ReleaseAsync(Guid agentId, string holder, CancellationToken ct = default);

    /// <summary>The agent's lease row, or null when it holds none.</summary>
    Task<LeaseRecord?> GetAsync(Guid agentId, CancellationToken ct = default);
}
