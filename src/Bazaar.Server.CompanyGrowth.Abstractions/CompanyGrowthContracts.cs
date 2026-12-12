namespace Bazaar.Server.CompanyGrowth;

/// <summary>Body of <c>POST /company/agents</c> (docs/design/45 section 1.15b, PROPOSED). A blank <c>Models</c> takes the default agent route's whitelist.</summary>
/// <param name="Name">The agent's name and its template name.</param>
/// <param name="Prompt">The Soul prompt.</param>
/// <param name="Tools">Tools the template asks for. Any entry needs the owner's device-signed grant (doc 15).</param>
/// <param name="Models">Provider-qualified models the template may run on.</param>
/// <param name="Role">An optional role name stamped on the agent, as the team roster does.</param>
public sealed record AddAgentRequest(string? Name, string? Prompt, string[]? Tools, string[]? Models, string? Role);

/// <summary>Answer of <c>POST /company/agents</c>. <c>AgentId</c> is null while the template waits for the owner's tool grant.</summary>
/// <param name="Status"><c>hired</c> or <c>awaiting_tool_grant</c>.</param>
/// <param name="TemplateId">The Talent Pool template id.</param>
/// <param name="Version">The template version.</param>
/// <param name="AgentId">The new agent, or null while a grant is missing.</param>
public sealed record AddAgentResponse(string Status, string TemplateId, int Version, string? AgentId);

/// <summary>Body of <c>POST /company/chats</c>. <c>Kind</c> is <c>project</c> (the default) or <c>dm</c>, which needs exactly one agent.</summary>
/// <param name="Title">The chat title. Required for a project chat.</param>
/// <param name="Kind"><c>project</c> or <c>dm</c>.</param>
/// <param name="AgentIds">Agents to add.</param>
public sealed record CreateChatRequest(string? Title, string? Kind, Guid[]? AgentIds);

/// <summary>Answer of <c>POST /company/chats</c>.</summary>
/// <param name="GcId">The chat.</param>
/// <param name="Added">The agents added.</param>
public sealed record CreateChatResponse(Guid GcId, Guid[] Added);
