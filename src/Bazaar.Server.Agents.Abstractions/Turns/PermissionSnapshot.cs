using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The dynamic permission facts of one agent, shown to the model as a short server-authored snapshot (doc 17). It is
/// information for the model and grants nothing; the dispatcher still decides from the real policy state.
/// </summary>
/// <param name="Taint">The worst taint across the agent's active sessions (doc 15).</param>
public sealed record PermissionSnapshot(TaintState Taint);

/// <summary>Reads an agent's permission snapshot. Implementations fail closed: a read that cannot complete throws.</summary>
public interface IPermissionSnapshotSource
{
    /// <summary>The snapshot now, or null when this host has no permission source.</summary>
    Task<PermissionSnapshot?> ReadAsync(Guid agentId, CancellationToken cancellationToken);
}
