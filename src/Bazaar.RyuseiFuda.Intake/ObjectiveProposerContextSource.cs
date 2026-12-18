using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;

namespace Bazaar.RyuseiFuda.Intake;

/// <summary>
/// The objective-to-backlog proposer (docs/design/12, "Agent task creation (intake)" [PROPOSED]). It is read-only: on every turn it adds
/// a short section naming the active objectives that have no open task yet and whose dependencies are done, so an agent that holds
/// <c>kanban.create_task</c> can break them into cards. It writes nothing and wakes nobody.
/// </summary>
public sealed class ObjectiveProposerContextSource(IIntakeObjectives objectives, IntakeOptions options) : IContextSource
{
    /// <summary>The context item id.</summary>
    public const string ItemId = "intake:objectives";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContextSourceItem>> ReadAsync(TurnContextRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (options.Mode == IntakeMode.Off || options.ProjectId is not { } project)
        {
            return [];
        }

        var needy = (await objectives.ListAsync(cancellationToken).ConfigureAwait(false))
            .Where(o => o.Status == RoadmapStatus.Active && o.OpenTasks == 0 && o.DependenciesDone)
            .Take(Math.Max(1, options.ProposerMaxObjectives))
            .ToList();
        if (needy.Count == 0)
        {
            return [];
        }

        var lines = needy.Select(o => $"- {o.Path}: {o.Title}");
        var text = (request.Profile == HarnessProfile.Freehand
            ? $"Active roadmap objectives with no open task (board {project:D}):\n"
            : $"Active roadmap objectives with no open task (board {project:D}). Break one into cards with kanban.create_task, naming it in `objective`:\n") + string.Join('\n', lines);
        return [new ContextSourceItem(ItemId, string.Join('|', needy.Select(o => o.Path)), text, ContextSection.TaskState)];
    }
}
