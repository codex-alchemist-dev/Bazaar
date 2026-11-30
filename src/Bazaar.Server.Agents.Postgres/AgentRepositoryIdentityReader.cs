using Bazaar.Server.Agents.Data;
using Bazaar.Server.SoulProfile;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Reads the agent's display name, role and model label from the agent row (doc 06, doc 24 Org directory). Both are free text and
/// empty when unset; the model label is set when the first agent is seeded.
/// </summary>
public sealed class AgentRepositoryIdentityReader(NpgsqlDataSource dataSource) : IAgentIdentityReader
{
    public async Task<AgentIdentity?> ReadAsync(Guid agentId, CancellationToken cancellationToken = default) =>
        await new AgentRepository(dataSource).GetListingAsync(agentId, cancellationToken).ConfigureAwait(false) is { } agent
            ? new AgentIdentity(agent.Name, agent.Role ?? "", agent.Model ?? "")
            : null;
}
