using System.Collections.Immutable;
using System.Text.Json;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using SecuritySessionTaint = Bazaar.Server.Security.Taint.SessionTaint;

namespace Bazaar.Server.CodingPermissions;

/// <summary>
/// Reads an agent's permission snapshot (doc 17): the session taint from the same directory the dispatcher's gate reads, the
/// tools the policy refuses for an actor turn (from the non-counting probe), and the agent's live approvals. Each part is read
/// from the engine that enforces it, so the snapshot cannot show a state the policy does not hold.
/// </summary>
/// <remarks>
/// A snapshot needs its taint reader. Without it the provider returns null and nothing is shown. The other two parts are
/// optional: a host without a registry or a grant reader shows "none" for them. A read failure throws, so the caller fails closed.
/// The probe runs with no session of its own, since the taint is passed in, and it never consumes a rate bucket.
/// </remarks>
public sealed class PermissionSnapshotProvider(
    IAgentSessionTaintReader? taint,
    IAgentSessionDirectory? sessions = null,
    CapabilityRegistry? registry = null,
    IToolPolicyEngine? policy = null,
    IGrantedApprovalReader? grants = null,
    TimeProvider? time = null) : IPermissionSnapshotSource
{
    private static readonly JsonElement _noArgs = JsonElement.Parse("{}");

    private readonly IAgentSessionTaintReader? _taint = taint;
    private readonly IAgentSessionDirectory? _sessions = sessions;
    private readonly CapabilityRegistry? _registry = registry;
    private readonly IToolPolicyEngine? _policy = policy;
    private readonly IGrantedApprovalReader? _grants = grants;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<PermissionSnapshot?> ReadAsync(Guid agentId, CancellationToken cancellationToken)
    {
        if (_taint is null)
        {
            return null;
        }

        var agent = agentId.ToString("D");
        var level = await _taint.GetActiveTaintAsync(agent, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        var withheld = WithheldFor(agent, level, now);
        var granted = await GrantedFor(agent, now, cancellationToken).ConfigureAwait(false);

        return new PermissionSnapshot(level, withheld, granted);
    }

    /// <summary>Live approvals of the agent's active sessions. Without a directory or a grant reader there is nothing to list.</summary>
    private async Task<IReadOnlyList<GrantedApproval>> GrantedFor(string agent, DateTimeOffset now, CancellationToken ct)
    {
        if (_grants is null || _sessions is null)
        {
            return [];
        }

        var active = await _sessions.ListActiveAsync(agent, ct).ConfigureAwait(false);
        return await _grants.ListGrantedAsync(agent, active, now, ct).ConfigureAwait(false);
    }

    private List<string> WithheldFor(string agent, TaintState level, DateTimeOffset now)
    {
        if (_registry is null || _policy is null)
        {
            return [];
        }

        var taint = new SecuritySessionTaint(level, ImmutableArray<TaintSource>.Empty);
        var withheld = new List<string>();
        foreach (var tool in _registry.Tools)
        {
            var context = new DispatchContext(agent, Guid.Empty, SessionRoles.Actor, tool.Name, null, null, _noArgs, taint, now);
            if (_policy.Probe(context).Outcome == PolicyOutcome.Deny)
            {
                withheld.Add(tool.Name);
            }
        }

        return withheld;
    }
}
