namespace Bazaar.Client.Icons;

/// <summary>
/// The client's line icons (docs/design/100 section 4, Icons). Each one is drawn on a 24 unit grid, stroked at 1.75 with round caps and
/// joins, and takes the text colour; <see cref="IconCatalog"/> holds the geometry.
/// </summary>
public enum IconKind
{
    /// <summary>A speech bubble: group chats and direct messages.</summary>
    Chat,

    /// <summary>A dial gauge: the start dashboard.</summary>
    Dashboard,

    /// <summary>Three kanban columns: the dependency board.</summary>
    Board,

    /// <summary>Stars joined by lines: the Constellation knowledge graph.</summary>
    Constellation,

    /// <summary>A safe with a wheel dial: the Vault.</summary>
    Vault,

    /// <summary>A calendar page: the company calendar and schedules.</summary>
    Schedule,

    /// <summary>A route from a start marker to a flag: the roadmap.</summary>
    Roadmap,

    /// <summary>A briefcase: the workday and work-life simulation.</summary>
    Workday,

    /// <summary>A lightning bolt: skills.</summary>
    Skills,

    /// <summary>A gear: settings.</summary>
    Settings,

    /// <summary>A magnifier: search.</summary>
    Search,

    /// <summary>A paper plane: send.</summary>
    Send,

    /// <summary>A paper clip: attach a file.</summary>
    Attach,

    /// <summary>A bell: notifications.</summary>
    Bell,

    /// <summary>A check mark: done or accepted.</summary>
    Check,

    /// <summary>A warning triangle: something needs attention.</summary>
    Alert,

    /// <summary>A clock face: time, age or waiting.</summary>
    Clock,

    /// <summary>A head and shoulders: a person.</summary>
    User,

    /// <summary>A robot head with an antenna: an agent member.</summary>
    Agent,

    /// <summary>A hash sign: a group chat channel.</summary>
    Hash,

    /// <summary>Two chain links: a link.</summary>
    Link,

    /// <summary>A padlock: locked or private.</summary>
    Lock,

    /// <summary>Three dots: more actions.</summary>
    More,

    /// <summary>A chevron pointing left: back or collapse.</summary>
    ChevronLeft,

    /// <summary>A chevron pointing right: forward or expand.</summary>
    ChevronRight,

    /// <summary>A chevron pointing down: open a list.</summary>
    ChevronDown,

    /// <summary>A plus sign: add or create.</summary>
    Plus,

    /// <summary>A cross: close or dismiss.</summary>
    Close,

    /// <summary>A branch splitting from a line: a git branch.</summary>
    GitBranch,

    /// <summary>A line and a returning arrow: a pull request.</summary>
    PullRequest,

    /// <summary>A window with a prompt: a terminal.</summary>
    Terminal,

    /// <summary>Angle brackets and a slash: code.</summary>
    Code,

    /// <summary>A shield with a check: an approval.</summary>
    Approval,

    /// <summary>A tray: the inbox.</summary>
    Inbox,

    /// <summary>A box with a lid: archive.</summary>
    Archive,

    /// <summary>A five-pointed star: favourite.</summary>
    Star,

    /// <summary>A funnel: filter.</summary>
    Filter,

    /// <summary>Two four-pointed sparkles: an AI suggestion.</summary>
    Sparkles,

    /// <summary>A keyboard: keys and shortcuts.</summary>
    Keyboard,

    /// <summary>An open ring: a status dot outline.</summary>
    Circle,

    /// <summary>A solid dot: a filled status dot.</summary>
    DotFilled,

    /// <summary>A pencil: edit.</summary>
    Edit,

    /// <summary>A bin: delete.</summary>
    Trash,

    /// <summary>A box with an arrow leaving it: open outside the app.</summary>
    ExternalLink,

    /// <summary>Two arrows chasing round a circle: refresh.</summary>
    Refresh,

    /// <summary>A window with a left column: toggle the sidebar.</summary>
    Sidebar,

    /// <summary>A window with a right column: toggle the right panel.</summary>
    PanelRight,

    /// <summary>The command loop sign: the command palette.</summary>
    Command,
}
