using Bazaar.Client.Calcinato.Mnemonics;
using Bazaar.Client.CompanyGrowth.Avalonia;
using Bazaar.Client.Constellation;
using Bazaar.Client.Council;
using Bazaar.Client.Gc;
using Bazaar.Client.GeneticMemory.Avalonia;
using Bazaar.Client.GitGui;
using Bazaar.Client.Kodo;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Portability.Avalonia;
using Bazaar.Client.Presence;
using Bazaar.Client.PullRequests;
using Bazaar.Client.RyuseiFuda.Panes;
using Bazaar.Client.Settings;
using Bazaar.Client.MemoryInbox.Avalonia;
using Bazaar.Client.Skills.Avalonia;
using Bazaar.Client.Souls;
using Bazaar.Client.TalentPool.Avalonia;
using Bazaar.Client.TimeMachine;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Linux;

/// <summary>
/// The client module of the Linux head itself: the palette commands no feature module owns. These are "open this pane" commands
/// for panes that have no navigation command of their own, the update check, the default-app and default-terminal
/// registration commands (doc 30 section 1), and Quit. A feature module's own navigation commands (<c>nav.gc.first</c> and so
/// on) stay with that module; <see cref="ModuleNavigation"/> only says which pane each one opens.
/// </summary>
public sealed class LinuxHeadModule : IClientModule
{
    /// <summary>The module id in the client manifest.</summary>
    public const string ModuleId = "bazaar.linux.head";

    /// <summary>Id of the Quit command.</summary>
    public const string QuitCommandId = "app.quit";

    /// <summary>A command that opens one pane kind.</summary>
    /// <param name="Command">The palette entry and its default mnemonic.</param>
    /// <param name="PaneKind">The pane kind it opens.</param>
    public sealed record PaneCommand(ClientCommandContribution Command, string PaneKind);

    /// <summary>The head's own pane commands.</summary>
    public static IReadOnlyList<PaneCommand> PaneCommands { get; } =
    [
        new(new("nav.vault", "Vault search", "vault"), PaneKinds.VaultSearch),
        new(new("nav.org", "Org chart", "org"), PaneKinds.Org),
        new(new("nav.calendar", "Company calendar", "calendar"), PaneKinds.Calendar),
        new(new("nav.interrupts", "Interrupt stack", "stack") { Keywords = ["interrupts"] }, PaneKinds.InterruptStack),
        new(new("nav.ryusei.schedule", "RyuseiFuda schedule", "schedule"), PaneKinds.RyuseiSchedule),
        new(new("nav.ryusei.workday", "RyuseiFuda Workday", "workday"), PaneKinds.Workday),
        new(new("nav.analytics", "Agent analytics", "analytics"), PaneKinds.AgentAnalytics),
        new(new("nav.git.solar", "Git Solar System", "solar"), PaneKinds.GitSolarSystem),
        new(new("nav.git", "Git view", "repo") { Keywords = ["git"] }, GitGuiPaneKinds.View),
        new(new(CalcinatoCommands.TerminalCommandId, "Terminal, open the terminal pane", "terminal"), PaneKinds.Terminal),
    ];

    /// <summary>The pane each command owned by another module (or by the shell defaults) opens.</summary>
    public static IReadOnlyDictionary<string, string> ModuleNavigation { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [GcPaneModule.FirstCommandId] = GcPaneViewModel.PaneKind,
        [GcPaneModule.TopCommandId] = GcPaneViewModel.PaneKind,
        [ConstellationPaneModule.OpenCommandId] = PaneKinds.Constellation,
        // The three panes below own their palette commands (the module manifests); the head only maps each one to its pane.
        [TimeMachineModule.OpenCommandId] = ReplayScrubberViewModel.PaneKind,
        [GeneticMemoryReviewPaneModule.ReviewCommandId] = GeneticMemoryReviewPaneViewModel.PaneKind,
        [PortabilityImportPaneModule.ImportCommandId] = PortabilityImportPaneViewModel.PaneKind,
        [SettingsPaneModule.OpenCommandId] = PaneKinds.Settings,
        // The three client panes with no navigation of their own here: the Linux context has no command router, so the head maps their commands.
        [TalentPoolPaneModule.OpenCommandId] = PaneKinds.TalentPool,
        [SoulsPaneModule.OpenCommandId] = PaneKinds.Souls,
        [CompanyGrowthPaneModule.AddAgentCommandId] = PaneKinds.CompanyGrowth,
        [CompanyGrowthPaneModule.OpenChatCommandId] = PaneKinds.CompanyGrowth,
        [SkillsPaneModule.OpenCommandId] = PaneKinds.Skills,
        [MemoryInboxPaneModule.OpenCommandId] = PaneKinds.MemoryInbox,
        [PullRequestsPaneModule.OpenCommandId] = PaneKinds.PullRequests,
        // The Dashboard module owns its own command; the head only maps it to the pane (a second claim made the module-host skip this whole module).
        ["nav.dashboard"] = PaneKinds.Dashboard,
        [KanbanPaneModule.OpenCommandId] = PaneKinds.Kanban,
        [RoadmapPaneModule.OpenCommandId] = PaneKinds.Roadmap,
        // The board commands pane owns its three palette commands (doc 12, Client board commands); the head only maps them to it.
        [KanbanBoardCommandsPaneModule.CreateCommandId] = PaneKinds.RyuseiBoardCommands,
        [KanbanBoardCommandsPaneModule.PinCommandId] = PaneKinds.RyuseiBoardCommands,
        [KanbanBoardCommandsPaneModule.EdgeCommandId] = PaneKinds.RyuseiBoardCommands,
        // The acceptance criteria pane owns its palette command (doc 12, Acceptance contract); the head only maps it to the pane.
        [KanbanCriteriaPaneModule.OpenCommandId] = PaneKinds.RyuseiCriteria,
        // The Kodo, Council and Presence modules own their commands; the head only maps them to their panes, as above.
        [KodoMnemonics.StatusCommandId] = PaneKinds.KodoStatus,
        [KodoMnemonics.FleetCommandId] = PaneKinds.KodoFleet,
        [CouncilPaneModule.OpenCommandId] = PaneKinds.Council,
        [PresencePaneModule.OpenCommandId] = PaneKinds.Presence,
        // The unread list lives on the Dashboard (doc 28, start screen).
        ["nav.unread"] = PaneKinds.Dashboard,
    };

    /// <summary>The non-navigation commands: update check, default app, default terminal, Quit.</summary>
    public static IReadOnlyList<ClientCommandContribution> ActionCommands { get; } =
    [
        new(UpdateCoordinator.CheckCommandId, UpdateCheckCommand.Command.Title, "update"),
        new(UpdateCoordinator.RestartCommandId, "Restart to apply update", "restart"),
        new(DefaultAppCommands.RegisterId, DefaultAppCommands.All[0].Title, "regapp"),
        new(DefaultAppCommands.StatusId, DefaultAppCommands.All[1].Title, "appstatus"),
        new(DefaultAppCommands.UnregisterId, DefaultAppCommands.All[2].Title, "unregapp"),
        new(DefaultTerminalCommands.RegisterId, DefaultTerminalCommands.All[0].Title, "regterm"),
        new(DefaultTerminalCommands.StatusId, DefaultTerminalCommands.All[1].Title, "termstatus"),
        new(DefaultTerminalCommands.UnregisterId, DefaultTerminalCommands.All[2].Title, "unregterm"),
        new(QuitCommandId, "Quit", "quit"),
    ];

    private static IEnumerable<ClientCommandContribution> AllCommands() => PaneCommands.Select(p => p.Command).Concat(ActionCommands);

    /// <inheritdoc />
    public ModuleManifest Manifest { get; } = FirstPartyManifest.Create(
        typeof(LinuxHeadModule),
        ModuleId,
        [],
        ["storage:local", "process:spawn"],
        AllCommands().Select(c => c.Id).ToArray());

    /// <inheritdoc />
    public void Register(ClientModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var command in AllCommands())
        {
            builder.AddCommand(command);
        }
    }
}
