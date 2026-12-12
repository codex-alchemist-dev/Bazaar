namespace Bazaar.Client.CompanyGrowth;

/// <summary>What the owner typed into the add-agent form (doc 45 section 1.15b, Client screens). Blank lists are sent as no list.</summary>
/// <param name="Name">The agent's name.</param>
/// <param name="Prompt">The Soul prompt.</param>
/// <param name="Role">Optional role name.</param>
/// <param name="Tools">Tools the template asks for. Any entry needs the owner's signed grant.</param>
/// <param name="Models">Provider-qualified models. Empty means the server's default route.</param>
public sealed record AddAgentInput(string Name, string Prompt, string? Role, IReadOnlyList<string> Tools, IReadOnlyList<string> Models);

/// <summary>How the server answered <c>POST /company/agents</c>.</summary>
public enum AddAgentStatus
{
    /// <summary>201: the agent exists and will onboard.</summary>
    Hired,

    /// <summary>202: the template is released, but its tools wait for the owner's signed grant.</summary>
    AwaitingToolGrant,

    /// <summary>400: the request or manifest was refused.</summary>
    Invalid,

    /// <summary>403: the session is not the owner's.</summary>
    NotOwner,

    /// <summary>409: refused, for example a model off the whitelist or no default route.</summary>
    Refused,

    /// <summary>Anything else: the server could not take the request.</summary>
    Unavailable,
}

/// <summary>Outcome of one add-agent request.</summary>
/// <param name="Status">What happened.</param>
/// <param name="TemplateId">Template id, when the server named one.</param>
/// <param name="Version">Template version, when the server named one.</param>
/// <param name="AgentId">The new agent, only for <see cref="AddAgentStatus.Hired"/>.</param>
public sealed record AddAgentOutcome(AddAgentStatus Status, string? TemplateId = null, int Version = 0, string? AgentId = null);

/// <summary>What the owner chose in the open-chat form.</summary>
/// <param name="Title">The chat title. Blank is allowed for a direct chat.</param>
/// <param name="Direct">True for a direct chat with exactly one agent.</param>
/// <param name="AgentIds">The agents to add.</param>
public sealed record OpenChatInput(string Title, bool Direct, IReadOnlyList<string> AgentIds);

/// <summary>How the server answered <c>POST /company/chats</c>.</summary>
public enum OpenChatStatus
{
    /// <summary>201 or 200: the chat exists.</summary>
    Opened,

    /// <summary>400: a blank or long title, too many agents, or a bad id.</summary>
    Invalid,

    /// <summary>403: the session is not the owner's.</summary>
    NotOwner,

    /// <summary>404: an agent id is not an agent.</summary>
    AgentNotFound,

    /// <summary>Anything else: the server could not take the request.</summary>
    Unavailable,
}

/// <summary>Outcome of one open-chat request.</summary>
/// <param name="Status">What happened.</param>
/// <param name="GcId">The chat, when opened.</param>
/// <param name="Added">The agents added.</param>
public sealed record OpenChatOutcome(OpenChatStatus Status, string? GcId = null, IReadOnlyList<string>? Added = null);

/// <summary>The owner's run-time growth routes (doc 45 section 1.15b). Never throws for a refusal; a transport failure is <c>Unavailable</c>.</summary>
public interface ICompanyGrowthPort
{
    /// <summary>Sends <c>POST /company/agents</c>.</summary>
    Task<AddAgentOutcome> AddAgentAsync(AddAgentInput input, CancellationToken cancellationToken);

    /// <summary>Sends <c>POST /company/chats</c>.</summary>
    Task<OpenChatOutcome> OpenChatAsync(OpenChatInput input, CancellationToken cancellationToken);
}
