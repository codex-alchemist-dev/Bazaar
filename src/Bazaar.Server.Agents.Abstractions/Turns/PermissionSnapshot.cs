using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The dynamic permission facts of one agent, shown to the model as a short server-authored snapshot (doc 17). It is
/// information for the model and grants nothing; the dispatcher still decides from the real policy state.
/// </summary>
/// <param name="Taint">The worst taint across the agent's active sessions (doc 15).</param>
/// <param name="WithheldTools">Tools the policy refuses for an actor turn right now, by name (probe only, no quota counted).</param>
/// <param name="Approvals">The agent's approved calls that are not yet used. Tool and expiry only.</param>
public sealed record PermissionSnapshot(
    TaintState Taint,
    IReadOnlyList<string>? WithheldTools = null,
    IReadOnlyList<GrantedApproval>? Approvals = null)
{
    /// <summary>Compatible constructor from before the probe and approvals were added (doc 49 section 8: nothing is removed without a deprecation release).</summary>
    /// <param name="taint">The worst taint across the agent's active sessions.</param>
    public PermissionSnapshot(TaintState taint)
        : this(taint, null, null)
    {
    }

    /// <summary>Compatible deconstruction of the original single-component shape.</summary>
    /// <param name="taint">The worst taint across the agent's active sessions.</param>
    public void Deconstruct(out TaintState taint) => taint = Taint;

    /// <summary>The withheld tools, never null.</summary>
    public IReadOnlyList<string> Withheld => WithheldTools ?? [];

    /// <summary>The live approvals, never null.</summary>
    public IReadOnlyList<GrantedApproval> Granted => Approvals ?? [];
}

/// <summary>Reads an agent's permission snapshot. Implementations fail closed: a read that cannot complete throws.</summary>
public interface IPermissionSnapshotSource
{
    /// <summary>The snapshot now, or null when this host has no permission source.</summary>
    Task<PermissionSnapshot?> ReadAsync(Guid agentId, CancellationToken cancellationToken);
}
