namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// Reads the principal id out of a <see cref="GraphViewer"/> for contributors that filter by membership (doc 19, "Visibility").
/// A viewer is the owner (reads everything), an agent (<c>agent:&lt;guid&gt;</c>) or anyone else, who has no principal here and
/// so reads no membership-scoped node.
/// </summary>
public static class GraphViewerPrincipal
{
    private const string _agentPrefix = "agent:";

    /// <summary>The agent's principal id, or false for the owner and for viewers with no agent identity.</summary>
    public static bool TryGetAgentId(GraphViewer viewer, out Guid principalId)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var owner = viewer.AgentOwner;
        if (owner is not null)
        {
            var text = owner.StartsWith(_agentPrefix, StringComparison.Ordinal) ? owner[_agentPrefix.Length..] : owner;
            return Guid.TryParse(text, out principalId);
        }

        principalId = Guid.Empty;
        return false;
    }
}
