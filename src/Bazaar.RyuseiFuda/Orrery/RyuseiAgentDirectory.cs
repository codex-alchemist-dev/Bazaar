using System.Text.Json.Nodes;

namespace Bazaar.RyuseiFuda.Orrery;

/// <summary>
/// What the RyuseiFuda tool adapters need about the agents in one call: the calling agent as an actor (null when the caller
/// is unknown) and each named target that exists (missing targets are left out, so the adapter can refuse them).
/// </summary>
public sealed record RyuseiAgentLookup(RyuseiActor? Caller, IReadOnlyList<RyuseiTargetInfo> Targets)
{
    /// <summary>
    /// The directory entry for each requested target, in request order with duplicates kept, so the trigger rules still see
    /// a duplicate target and refuse it (doc 38, DuplicateTarget). Null when any requested target is not in the directory.
    /// </summary>
    public IReadOnlyList<RyuseiTargetInfo>? TargetsFor(IReadOnlyList<Guid> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);

        var infos = new List<RyuseiTargetInfo>(requested.Count);
        foreach (var id in requested)
        {
            var found = Targets.FirstOrDefault(t => t.AgentId == id);
            if (found is null)
            {
                return null;
            }

            infos.Add(found);
        }

        return infos;
    }
}

/// <summary>
/// Resolves the agents a RyuseiFuda tool call names. The tool adapters use it for the caller identity and for the target
/// project and active flag that <see cref="RyuseiTriggerService"/> checks. It is a read and changes nothing.
/// </summary>
public interface IRyuseiAgentDirectory
{
    /// <summary>Resolves the calling agent and the target agents in one lookup. Ids not found are absent from the result.</summary>
    Task<RyuseiAgentLookup> ResolveAsync(Guid callerAgentId, IReadOnlyCollection<Guid> targetAgentIds, CancellationToken ct);
}

/// <summary>Shared refusal shapes for the RyuseiFuda tool adapters. The text is fixed, never model text.</summary>
public static class RyuseiToolCallers
{
    /// <summary>The result for a call whose caller the directory does not know (or that is retired).</summary>
    public static JsonObject UnknownCaller() =>
        RyuseiToolContract.BuildResult(RyuseiTriggerResult.Refused(
            RyuseiRefusal.NotAuthorized, "The calling agent is not in the agent directory."));

    /// <summary>The result for a schedule call that names an agent the directory does not know.</summary>
    public static JsonObject UnknownTarget() =>
        RyuseiToolContract.BuildRefusal("Every target must be a known agent.");
}
