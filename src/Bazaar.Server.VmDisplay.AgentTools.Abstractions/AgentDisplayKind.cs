namespace Bazaar.Server.VmDisplay.AgentTools;

/// <summary>Which of an agent's own displays a tool call addresses.</summary>
public enum AgentDisplayKind
{
    /// <summary>The agent's Linux VM.</summary>
    Linux,

    /// <summary>The agent's Windows VM.</summary>
    Windows,

    /// <summary>The agent's browser session.</summary>
    Browser,
}
