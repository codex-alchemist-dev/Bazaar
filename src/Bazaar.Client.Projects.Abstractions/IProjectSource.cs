namespace Bazaar.Client.Projects;

/// <summary>
/// The port the desktop heads read the projects a person may pick from. The v1 adapter reads the Org directory route as an interim
/// source (doc 93 section 8, PROPOSED); a membership-scoped route replaces it without changing callers.
/// </summary>
public interface IProjectSource
{
    /// <summary>Lists the projects. A source that cannot answer throws; callers treat that as no project.</summary>
    Task<IReadOnlyList<ClientProject>> ListAsync(CancellationToken cancellationToken);
}
