using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.Skills;

/// <summary>
/// The short skill index on the context assembler (docs/design/99-skills-module.md section 3.3, doc 06): the name and one-line description of the
/// skills this agent was granted and the owner approved. Only names and descriptions go in; the body arrives only through <c>skills.load</c>.
/// An agent with no grant gets nothing. The index is read-only and wakes nobody.
/// </summary>
public sealed class SkillsContextSource(SkillService service) : IContextSource
{
    /// <summary>The context item id.</summary>
    public const string ItemId = "skills:index";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entries = await service.IndexForAsync(request.AgentId, cancellationToken).ConfigureAwait(false);
        if (entries.Count == 0)
        {
            return [];
        }

        var text = "Skills you may load with skills.load (guidance text only; a skill gives you no tool or permission):\n"
            + string.Join('\n', entries.Select(e => $"- {e.Name}: {e.Description}"));
        return [new ContextSourceItem(ItemId, string.Join('|', entries.Select(e => e.Name)), text, ContextSection.Vault)];
    }
}
