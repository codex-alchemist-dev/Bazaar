namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// Builds the <see cref="GraphViewer"/> for an agent (doc 19, "Visibility"). The Constellation module registers the
/// implementation, which takes the agent's areas and projects from the Vault's own caller, so the HTTP route never names the
/// Vault's access rule.
/// </summary>
public interface IGraphViewerFactory
{
    /// <summary>The viewer for a read made by an agent: its own areas, the shared areas and its project areas.</summary>
    GraphViewer ForAgent(Guid agentId);
}
