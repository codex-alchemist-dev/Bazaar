using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>Cover assignment mode (doc 09, <c>schedule.cover_assignment</c>): <c>auto</c> or <c>owner-chosen</c>. Read from <c>Bazaar:WorkLife:Cover:Assignment</c> until the settings key is read by the module.</summary>
public sealed class CoverOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Bazaar:WorkLife:Cover";

    /// <summary><c>auto</c> (default) or <c>owner-chosen</c>.</summary>
    public string Assignment { get; set; } = "auto";
}

/// <summary>
/// The cover resolver (docs/design/09, "Cover", WP6 [PROPOSED]). The assigned cover (<c>agent_schedule.cover_agent_id</c>) wins when it is not
/// retired and not on vacation. With <c>auto</c> assignment the fallback is an active agent with the same role, not on vacation, that is
/// on shift now when one is (a shift overlap), else the first by id. Never the agent itself. Null when nobody qualifies.
/// </summary>
public sealed class PgCoverResolver(
    NpgsqlDataSource dataSource,
    IAgentStore agents,
    IAgentAvailabilityReader availability,
    IAgentDirectoryReader? directory = null,
    CoverOptions? options = null) : ICoverResolver
{
    /// <inheritdoc />
    public async ValueTask<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct)
    {
        if (await AssignedAsync(agentId, ct).ConfigureAwait(false) is { } assigned && assigned != agentId
            && await UsableAsync(assigned, ct).ConfigureAwait(false) is not null)
        {
            return assigned;
        }

        if (!string.Equals(options?.Assignment ?? "auto", "auto", StringComparison.OrdinalIgnoreCase) || directory is null
            || await agents.GetListingAsync(agentId, ct).ConfigureAwait(false) is not { Role: { Length: > 0 } role })
        {
            return null;
        }

        Guid? firstResting = null;
        foreach (var peer in (await directory.ListActiveAgentsAsync(ct).ConfigureAwait(false))
                     .Where(l => l.AgentId != agentId && string.Equals(l.Role, role, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(l => l.AgentId))
        {
            if (await UsableAsync(peer.AgentId, ct).ConfigureAwait(false) is not { } now)
            {
                continue;
            }

            if (now.CanWake)
            {
                return peer.AgentId;
            }

            firstResting ??= peer.AgentId;
        }

        return firstResting;
    }

    private async ValueTask<AgentWakeAvailability?> UsableAsync(Guid agentId, CancellationToken ct)
    {
        if (await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { State: not AgentState.Retired })
        {
            return null;
        }

        var now = await availability.GetAsync(agentId, ct).ConfigureAwait(false);
        return !now.CanWake && string.Equals(now.Reason, "on vacation", StringComparison.Ordinal) ? null : now;
    }

    private async Task<Guid?> AssignedAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT cover_agent_id FROM agent_schedule WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as Guid?;
    }
}
