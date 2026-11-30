namespace Bazaar.Client.Projects;

/// <summary>
/// The default project rule (doc 93 section 8): the last used project if it is still listed, else the only project, else none.
/// </summary>
public static class ProjectDefaults
{
    /// <summary>The project to select given the listed projects and the remembered one.</summary>
    public static Guid? Choose(IReadOnlyList<ClientProject> projects, Guid? lastUsed)
    {
        ArgumentNullException.ThrowIfNull(projects);
        if (lastUsed is { } remembered && projects.Any(p => p.Id == remembered))
        {
            return remembered;
        }

        return projects.Count == 1 ? projects[0].Id : null;
    }
}

/// <summary>
/// Chooses the project a desktop head starts with, and the explicit selection a person makes. The heads call
/// <see cref="ResolveWithinAsync"/> once at start, before any window opens, and pass the id to the pane feeds.
/// </summary>
public sealed class ProjectSelection(IProjectSource source, IProjectSelectionStore store)
{
    private readonly IProjectSource _source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly IProjectSelectionStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>The project to use now: the default rule over the listed projects. Throws when the source cannot list.</summary>
    public async Task<Guid?> ResolveAsync(CancellationToken cancellationToken)
    {
        var projects = await _source.ListAsync(cancellationToken).ConfigureAwait(false);
        return ProjectDefaults.Choose(projects, _store.Load());
    }

    /// <summary>
    /// Resolves within <paramref name="budget"/>. Any failure, including the budget running out, means no project; the failure is
    /// reported in one line and never blocks a start.
    /// </summary>
    public async Task<Guid?> ResolveWithinAsync(TimeSpan budget, Action<string> report)
    {
        ArgumentNullException.ThrowIfNull(report);
        try
        {
            using var cancellation = new CancellationTokenSource(budget);
            return await ResolveAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or InvalidDataException or IOException)
        {
            report($"Bazaar: no project selected ({ex.Message}).");
            return null;
        }
    }

    /// <summary>Remembers <paramref name="projectId"/> when it is listed. Returns false when it is not listed or cannot be saved.</summary>
    public async Task<bool> SelectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var projects = await _source.ListAsync(cancellationToken).ConfigureAwait(false);
        return projects.Any(p => p.Id == projectId) && _store.Save(projectId);
    }
}
