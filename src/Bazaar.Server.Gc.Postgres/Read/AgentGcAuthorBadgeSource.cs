using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Read;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Role and model badge text for GC authors (doc 02, GC message badge fields). The owner and humans get <c>owner</c> and
/// <c>human</c>; an agent gets the role and model label on its agent row (doc 24). System and bridge authors, and agents the
/// store does not know, get no badge. Without an agent store every agent's badge stays unknown.
/// </summary>
public sealed class AgentGcAuthorBadgeSource(IAgentStore? agents, NpgsqlDataSource? humans = null) : IGcAuthorBadgeSource
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, GcAuthorBadge>> GetBadgesAsync(IReadOnlyCollection<GcBadgeAuthor> authors, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(authors);
        var badges = new Dictionary<Guid, GcAuthorBadge>();
        foreach (var author in authors)
        {
            if (badges.ContainsKey(author.AuthorId))
                continue;

            switch (author.Kind)
            {
                case "owner":
                    badges[author.AuthorId] = new GcAuthorBadge("owner", null, await HumanNameAsync(author.AuthorId, ct).ConfigureAwait(false));
                    break;
                case "human":
                    badges[author.AuthorId] = new GcAuthorBadge("human", null, await HumanNameAsync(author.AuthorId, ct).ConfigureAwait(false));
                    break;
                case "agent" when agents is not null:
                    var listing = await agents.GetListingAsync(author.AuthorId, ct).ConfigureAwait(false);
                    if (listing is not null && (listing.Role is not null || listing.Model is not null || !string.IsNullOrWhiteSpace(listing.Name)))
                        badges[author.AuthorId] = new GcAuthorBadge(listing.Role, listing.Model, string.IsNullOrWhiteSpace(listing.Name) ? null : listing.Name);
                    break;
            }
        }

        return badges;
    }

    /// <summary>The human's display name (remote component's <c>human</c> table), or null when the table or the row is absent.</summary>
    private async ValueTask<string?> HumanNameAsync(Guid id, CancellationToken ct)
    {
        if (humans is null)
            return null;

        try
        {
            await using var command = humans.CreateCommand("SELECT display_name FROM human WHERE id = $1");
            command.Parameters.AddWithValue(id);
            return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return null;
        }
    }
}
