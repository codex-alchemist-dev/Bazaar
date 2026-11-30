namespace Bazaar.Client.Projects;

/// <summary>A project a person may pick for the Kanban board and the Schedule pane (doc 93 section 8).</summary>
public sealed record ClientProject(Guid Id, string Name);
