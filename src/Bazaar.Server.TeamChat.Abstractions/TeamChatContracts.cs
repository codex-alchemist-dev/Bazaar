namespace Bazaar.Server.TeamChat;

/// <summary>The agent tool names of the team chat module (docs/design/93, section 10 [PROPOSED]).</summary>
public static class TeamChatTools
{
    /// <summary>Starts a project GC, owner included, with a visible opening ping.</summary>
    public const string Start = "gc.start";

    /// <summary>Posts one message with @mentions and attachments in a GC the caller is in.</summary>
    public const string Ping = "gc.ping";

    /// <summary>Assigns a card to a teammate and says so in the card's GC, with the card attached.</summary>
    public const string HandOff = "kanban.hand_off";
}

/// <summary>How strictly an agent-started GC must tie to a roadmap objective.</summary>
public enum TeamChatMode
{
    /// <summary>The tools refuse every call.</summary>
    Off,

    /// <summary>A started GC must name a planned or active objective. The default: the objective is the GC's topic.</summary>
    Objective,

    /// <summary>The objective is optional; when given, it is still checked.</summary>
    Free,
}

/// <summary>Operator configuration under <c>Bazaar:TeamChat</c>. Off in behaviour until <see cref="Enabled"/> is true.</summary>
public sealed class TeamChatOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:TeamChat";

    /// <summary>The longest GC title.</summary>
    public const int TitleMaxLength = 120;

    /// <summary>Whether the tools are offered at all. Default false: a fresh install changes nothing until the team setup turns it on.</summary>
    public bool Enabled { get; set; }

    /// <summary>Whether and how strictly a started GC must name an objective. Default <see cref="TeamChatMode.Objective"/>.</summary>
    public TeamChatMode Mode { get; set; } = TeamChatMode.Objective;

    /// <summary>Most GCs one agent may start in a UTC day.</summary>
    public int MaxGcsPerAgentPerDay { get; set; } = 3;

    /// <summary>Most GCs all agents together may start in a UTC day.</summary>
    public int MaxGcsPerDay { get; set; } = 12;

    /// <summary>Most agents named in one <c>gc.start</c>, the caller and the owner not counted.</summary>
    public int MaxMembers { get; set; } = 6;

    /// <summary>Longest message the tools post, in UTF-8 bytes.</summary>
    public int MaxMessageBytes { get; set; } = 4000;

    /// <summary>Calls per agent per hour of <c>gc.ping</c> and <c>kanban.hand_off</c> (also each tool's policy quota).</summary>
    public int MaxPostsPerAgentPerHour { get; set; } = 30;
}
