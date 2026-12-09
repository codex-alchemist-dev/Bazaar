using Bazaar.RyuseiFuda.Roadmap;

namespace Bazaar.RyuseiFuda.Intake;

/// <summary>One objective as the intake needs it.</summary>
/// <param name="Path">The Vault path; also the link reference on cards.</param>
/// <param name="Title">The objective title.</param>
/// <param name="Status">Planned, active, done or dropped.</param>
/// <param name="OpenTasks">Linked tasks that are not Done.</param>
/// <param name="LinkedTasks">All linked tasks.</param>
/// <param name="DependenciesDone">True when every objective it depends on is done or dropped.</param>
public sealed record IntakeObjective(string Path, string Title, RoadmapStatus Status, int OpenTasks, int LinkedTasks, bool DependenciesDone);

/// <summary>The roadmap as the intake reads it. Implemented over the roadmap read model; tests use a fake.</summary>
public interface IIntakeObjectives
{
    /// <summary>All objectives of the configured Vault, ordered by path.</summary>
    Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct);
}

/// <summary>Reads the objectives from <see cref="RoadmapSnapshotService"/>'s store (doc 38, layer 3). Nothing is cached.</summary>
public sealed class RoadmapIntakeObjectives(RoadmapSnapshotService roadmap, IntakeOptions options) : IIntakeObjectives
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<IntakeObjective>> ListAsync(CancellationToken ct)
    {
        if (options.VaultId is not { } vault)
        {
            return [];
        }

        var load = await roadmap.LoadAsync(vault, ct).ConfigureAwait(false);
        var view = RoadmapReadModel.Build(load.Documents, load.StatesByPath);
        var all = view.Phases.SelectMany(p => p.Objectives).Concat(view.UnphasedObjectives).OrderBy(o => o.Path, StringComparer.Ordinal).ToList();
        var bySlug = new Dictionary<string, RoadmapObjectiveView>(StringComparer.Ordinal);
        foreach (var objective in all)
        {
            bySlug.TryAdd(Slug(objective.Path), objective);
        }

        return [.. all.Select(o => new IntakeObjective(
            o.Path,
            o.Title,
            o.Status,
            o.Progress.LinkedTasks - o.Progress.Done,
            o.Progress.LinkedTasks,
            o.DependsOn.All(dep => !bySlug.TryGetValue(dep, out var d) || d.Status is RoadmapStatus.Done or RoadmapStatus.Dropped)))];
    }

    private static string Slug(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;
    }
}
