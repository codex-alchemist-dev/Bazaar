using Bazaar.Server.Agents.Data;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// Gives a hired roster agent its role (doc 45 section 1.15a, PROPOSED). Dispatch and the planning round look agents up by role name
/// (<c>Bazaar:Dispatch:EligibleRoles</c>, <c>Bazaar:Planning:ParticipantRoles</c>), and a hire leaves <c>agent.role</c> empty.
/// </summary>
internal static class RosterRoleStamp
{
    /// <summary>
    /// Sets the role to the roster role name unless the agent already has one. The hire is already recorded, so a failure here is swallowed
    /// (false) rather than repeating the hire; it never throws except for cancellation.
    /// </summary>
    public static async Task<bool> TryStampAsync(IAgentRoleWriter? writer, string? agentId, string role, CancellationToken ct)
    {
        if (writer is null || string.IsNullOrWhiteSpace(role) || !Guid.TryParse(agentId, out var id))
        {
            return false;
        }

        try
        {
            return await writer.SetRoleIfUnsetAsync(id, role, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
