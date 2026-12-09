using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Security.Taint;

namespace Bazaar.Server.CodingPermissions;

/// <summary>
/// Reads an agent's permission snapshot from the session taint directory (doc 15, "Reads for modules"), which is the same source
/// the dispatcher's taint gate reads. The snapshot therefore cannot show a level the policy does not see.
/// </summary>
/// <remarks>
/// Approvals granted for the session and tools withheld are not in the snapshot yet: no per-session approval reader is wired
/// into this provider. A read failure throws, so the caller fails closed.
/// </remarks>
public sealed class PermissionSnapshotProvider(IAgentSessionTaintReader? taint) : IPermissionSnapshotSource
{
    private readonly IAgentSessionTaintReader? _taint = taint;

    /// <inheritdoc />
    public async Task<PermissionSnapshot?> ReadAsync(Guid agentId, CancellationToken cancellationToken)
    {
        if (_taint is null)
        {
            return null;
        }

        var level = await _taint.GetActiveTaintAsync(agentId.ToString("D"), cancellationToken).ConfigureAwait(false);
        return new PermissionSnapshot(level);
    }
}
