using Bazaar.Server.Projects;

namespace Bazaar.Server.Twin;

/// <summary>Project titles from the Projects module (doc 93). A failed lookup answers null, and the pane shows the slug.</summary>
public sealed class ProjectStoreTitles(IProjectStore projects) : ITwinProjectTitles
{
    /// <inheritdoc />
    public async Task<string?> TitleAsync(string projectId, CancellationToken ct)
    {
        var record = await projects.GetAsync(projectId, ct).ConfigureAwait(false);
        return record?.Title;
    }
}

/// <summary>Used when the host has no Projects module: no titles.</summary>
public sealed class NoTwinProjectTitles : ITwinProjectTitles
{
    /// <inheritdoc />
    public Task<string?> TitleAsync(string projectId, CancellationToken ct) => Task.FromResult<string?>(null);
}
