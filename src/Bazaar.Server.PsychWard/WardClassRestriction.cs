using Bazaar.Server.CodingPermissions;
using Bazaar.Server.PsychWard.Abstractions;

namespace Bazaar.Server.PsychWard;

/// <summary>
/// Binds the Psych Ward to the permission gate (doc 26 section 1: "While admitted: pushes, merges and public posts are refused").
/// The gate asks before every push, merge and post call; an admitted agent is refused with a typed denial, and a line appears in the
/// stay's ward GC so the owner and the agent see why. A journal failure never lifts the refusal. A store failure throws, and the
/// gate then denies the call (fail closed).
/// </summary>
public sealed class WardClassRestriction(
    IPsychWardService ward,
    IWardStayStore stays,
    IWardJournal journal,
    TimeProvider? time = null) : IAgentClassRestriction
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async ValueTask<string?> RefusalAsync(string agentId, ToolCapabilityClass capabilityClass, string tool, CancellationToken cancellationToken)
    {
        var capability = capabilityClass switch
        {
            ToolCapabilityClass.Push => "push",
            ToolCapabilityClass.Merge => "merge",
            ToolCapabilityClass.Post => "post",
            _ => null,
        };
        if (capability is null || !Guid.TryParse(agentId, out var id))
        {
            return null;
        }

        var restrictions = await ward.GetRestrictionsAsync(id, cancellationToken).ConfigureAwait(false);
        var allowed = capability switch
        {
            "push" => restrictions.PushAllowed,
            "merge" => restrictions.MergeAllowed,
            _ => restrictions.PublicPostAllowed,
        };
        if (allowed)
        {
            return null;
        }

        if (await stays.GetLatestAsync(id, cancellationToken).ConfigureAwait(false) is { IsAdmitted: true } stay)
        {
            try
            {
                await journal.RefusedAsync(stay, capability, tool, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex; // the refusal stands; the GC line is the visible note
            }
        }

        return $"The agent is in the Psych Ward: a {(capability == "post" ? "public post" : capability)} is refused until it is discharged.";
    }
}
