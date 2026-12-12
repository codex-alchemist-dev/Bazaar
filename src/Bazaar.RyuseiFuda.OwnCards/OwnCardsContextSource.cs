using System.Security.Cryptography;
using System.Text;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.RyuseiFuda.OwnCards;

/// <summary>
/// Lists the agent's own open cards in the task-state section of every turn (docs/design/12, "Own open cards" [PROPOSED]; doc 06,
/// "Context assembly"). Read-only; wakes nobody.
/// </summary>
public sealed class OwnCardsContextSource(IAgentCardReader cards, OwnCardsOptions options) : IContextSource
{
    /// <summary>The context item id.</summary>
    public const string ItemId = "own-cards";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var max = Math.Max(1, options.MaxCardsInContext);

        // One extra row tells whether the list was cut.
        var rows = await cards.ListOpenAsync(request.AgentId, max + 1, cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return [];
        }

        var shown = rows.Take(max).ToList();
        var text = AgentCardsText.Format(shown, rows.Count > max);
        if (text is null)
        {
            return [];
        }

        var key = string.Join('|', shown.Select(c => $"{c.TaskId:N}:{c.Version}"));
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return [new ContextSourceItem(ItemId, version, text, ContextSection.TaskState)];
    }
}
