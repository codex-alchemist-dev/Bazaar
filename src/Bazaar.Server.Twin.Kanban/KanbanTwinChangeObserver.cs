using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Projects;
using Bazaar.Server.Twin;

namespace Bazaar.Server.Twin.Kanban;

/// <summary>
/// Tells the Twin that a project's board changed (doc 25 Digital Twin: "Kanban edit (debounced 10 min)"). The Kanban module knows a
/// board by its project id; the Twin knows a project by its slug, so the id is looked up in the Projects module. A board with no
/// known project, a missing Projects module or Twin, and a failed signal are all quiet: the card change is already committed and the
/// weekly full rebuild catches up. The Twin's coordinator does the debouncing; this class forwards every change.
/// </summary>
public sealed class KanbanTwinChangeObserver(Func<IProjectStore?> projects, Func<ITwinChangeSignal?> signal) : IKanbanChangeObserver
{
    /// <inheritdoc />
    public async Task OnBoardChangedAsync(Guid projectId, CancellationToken ct)
    {
        if (projects() is not { } store || signal() is not { } twin)
        {
            return;
        }

        var project = await store.GetByIdAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
        {
            return;
        }

        await twin.NotifyAsync(project.Slug, TwinChangeKind.KanbanEdited, ct).ConfigureAwait(false);
    }
}
