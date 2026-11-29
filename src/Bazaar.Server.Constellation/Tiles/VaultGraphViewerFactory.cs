using Bazaar.Server.Vault.Search;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// The Constellation's <see cref="IGraphViewerFactory"/>: an agent's viewer is built from the caller the Vault's own
/// <see cref="IVaultCallerFactory"/> gives it, so the graph and search read through one rule. With no Vault caller factory an agent
/// is a viewer with no agent owner, which reads nothing (fails closed).
/// </summary>
public sealed class VaultGraphViewerFactory(IServiceProvider services) : IGraphViewerFactory
{
    public GraphViewer ForAgent(Guid agentId)
    {
        var caller = (services.GetService(typeof(IVaultCallerFactory)) as IVaultCallerFactory)?.ForAgent(agentId);
        return caller is null || caller.IsOwner
            ? new GraphViewer(IsOwner: false, AgentOwner: null)
            : new GraphViewer(IsOwner: false, caller.AgentOwner) { Projects = caller.Projects.ToArray() };
    }
}
