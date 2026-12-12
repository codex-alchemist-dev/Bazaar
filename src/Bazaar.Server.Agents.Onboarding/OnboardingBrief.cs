using Bazaar.RyuseiFuda.Intake;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Roadmap;

namespace Bazaar.Server.Agents.Onboarding;

/// <summary>The production brief: objectives from the intake's roadmap reader, cards from the boards. Either source may be missing.</summary>
public sealed class OnboardingBrief(IIntakeObjectives? objectives, TaskService? tasks, IBoardDirectoryReader? boards) : IOnboardingBrief
{
    private static readonly string[] _columns = ["backlog", "ready", "in_progress", "review", "done"];

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ObjectiveLinesAsync(int max, CancellationToken ct)
    {
        if (objectives is null)
        {
            return [];
        }

        try
        {
            var all = await objectives.ListAsync(ct).ConfigureAwait(false);
            var pinned = all.Where(o => o.Status == RoadmapStatus.Active).ToList();
            if (pinned.Count == 0)
            {
                pinned = [.. all.Where(o => o.Status == RoadmapStatus.Planned)];
            }

            return [.. pinned.Take(max).Select(o => $"- {o.Path}: {o.Title}")];
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> BoardLinesAsync(int perColumn, CancellationToken ct)
    {
        if (tasks is null || boards is null)
        {
            return [];
        }

        try
        {
            var lines = new List<string>();
            foreach (var board in await boards.ListBoardsAsync(ct).ConfigureAwait(false))
            {
                var snapshot = await tasks.GetBoardSnapshotAsync(board.BoardId, ct).ConfigureAwait(false);
                var counts = _columns.Select(c => $"{c.Replace('_', ' ')} {snapshot.Cards.Count(card => card.State == c)}");
                lines.Add($"Board \"{board.Name}\": {string.Join(", ", counts)}.");
                foreach (var column in new[] { "ready", "in_progress" })
                {
                    foreach (var card in snapshot.Cards.Where(c => c.State == column).Take(perColumn))
                    {
                        lines.Add($"- {column.Replace('_', ' ')}: {card.Title}");
                    }
                }
            }

            return lines;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return [];
        }
    }
}
