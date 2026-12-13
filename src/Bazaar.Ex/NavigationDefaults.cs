namespace Bazaar.Ex;

/// <summary>
/// First-party navigation targets. Modules add their own through the module contract; the company
/// may lock or re-code any of these. Codes are part of the default vocabulary, not a fixed API.
/// </summary>
public static class NavigationDefaults
{
    public const string GcFirstCommandId = "nav.gc.first";
    public const string GcTopCommandId = "nav.gc.top";
    public const string RyuseiRoadmapCommandId = "nav.ryusei.roadmap";
    public const string RyuseiBoardCommandId = "nav.ryusei.board";
    public const string RyuseiBoardCreateCommandId = "ryusei.board.create";
    public const string RyuseiBoardPinCommandId = "ryusei.board.pin";
    public const string RyuseiBoardEdgeCommandId = "ryusei.board.edge";
    public const string RyuseiCriteriaOpenCommandId = "ryusei.criteria.open";
    public const string UnreadCommandId = "nav.unread";
    public const string SettingsCommandId = "nav.settings";
    public const string ConstellationCommandId = "nav.constellation";
    public const string DashboardCommandId = "nav.dashboard";
    public const string RemapCommandId = "nav.remap";

    // The Constellation pane's own commands (doc 100 section 3.3.1); the Constellation module owns them and contributes the same defaults.
    public const string ConstellationBackCommandId = "constellation.back";
    public const string ConstellationForwardCommandId = "constellation.forward";
    public const string ConstellationZoomInCommandId = "constellation.zoom-in";
    public const string ConstellationZoomOutCommandId = "constellation.zoom-out";

    /// <summary>The window menu (Bazaar.Windows.md section 4, DECIDED: <c>w</c>): lists the window commands.</summary>
    public const string WindowMenuCommandId = "nav.window";

    /// <summary>Focuses the chat region (DECIDED: <c>wc</c>).</summary>
    public const string WindowChatCommandId = "nav.window.chat";

    /// <summary>Focuses the editor pane, the IDE (DECIDED: <c>wi</c>).</summary>
    public const string WindowIdeCommandId = "nav.window.ide";

    /// <summary>Focuses the GC rail region (doc 100 section 3.2, <c>Space w</c> window regions).</summary>
    public const string WindowRailCommandId = "nav.window.rail";

    /// <summary>Focuses the panes region (doc 100 section 3.2, <c>Space w</c> window regions).</summary>
    public const string WindowPanesCommandId = "nav.window.panes";

    /// <summary>The prefix of the theme commands (doc 100 section 3.2, <c>Space t</c>); the rest of the id is the bundled theme name.</summary>
    public const string ThemeCommandPrefix = "theme.";

    /// <summary>The leader key as it appears in a mnemonic: a space.</summary>
    private const string _leader = " ";

    /// <summary>The mnemonic of the window menu; the window commands start with it.</summary>
    public const string WindowMenuMnemonic = "w";

    /// <summary>
    /// The leader groups of doc 100 section 3.2: <c>Space g</c> go (chats and panes), <c>Space w</c> window regions, <c>Space p</c> palette
    /// (<c>Space Space</c> is the palette key itself; <c>Space t</c> is the theme commands' own mnemonics, and <c>Space ?</c> is the router's
    /// key help). They are aliases, so the commands keep their typed mnemonics, and they are kept when a module owns the command, as the rail
    /// aliases are. The which-key list shows each group from these mnemonics, so a module adds to a group by giving a command a
    /// mnemonic that starts with the group's keys.
    /// </summary>
    public static IReadOnlyList<MnemonicAssignment> LeaderGroups { get; } = new[]
    {
        Leader(GcFirstCommandId, "GC list, first chat", "gc"),
        Leader(GcTopCommandId, "Most recent activity GC", "gt"),
        Leader(UnreadCommandId, "Unread", "gu"),
        Leader(DashboardCommandId, "Dashboard", "gd"),
        Leader(SettingsCommandId, "Settings", "gs"),
        Leader(RyuseiBoardCommandId, "RyuseiFuda board", "gk"),
        Leader(ConstellationCommandId, "Constellation", "go"),
        Leader(WindowChatCommandId, "Focus chat", "wc"),
        Leader(WindowIdeCommandId, "Focus IDE", "wi"),
        Leader(WindowRailCommandId, "Focus GC list", "wr"),
        Leader(WindowPanesCommandId, "Focus panes", "wp"),
        Leader(Bazaar.Client.Input.MnemonicTable.PaletteCommandId, WhichKey.PaletteTitle, "p"),
    };

    /// <summary>
    /// The rail aliases a head adds (doc 100 section 3.5): <c>m</c> navigates like <c>n</c>, so <c>mgc1</c> opens the first chat, and
    /// <c>ngc</c> takes a count, so <c>3ngc</c> opens the third. Kept apart from <see cref="Assignments"/> so a module that owns
    /// <see cref="GcFirstCommandId"/> keeps them.
    /// </summary>
    public static IReadOnlyList<MnemonicAssignment> RailAliases { get; } = new[]
    {
        new MnemonicAssignment(GcFirstCommandId, "GC list, first chat", "mgc1", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(GcFirstCommandId, "GC list, first chat", "ngc", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
    };

    public static IReadOnlyList<MnemonicAssignment> Assignments { get; } = new[]
    {
        new MnemonicAssignment(GcFirstCommandId, "GC list, first chat", "ngc1", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(GcTopCommandId, "Most recent activity GC", "topgc", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiRoadmapCommandId, "RyuseiFuda Roadmap", "nrfdrm", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiBoardCommandId, "RyuseiFuda board", "ryuseifuda", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiBoardCommandId, "RyuseiFuda board", "kanban", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(RyuseiBoardCreateCommandId, "Create board", "boardnew", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiBoardCreateCommandId, "Create board", "mkboard", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(RyuseiBoardPinCommandId, "Pin card to board", "boardpin", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiBoardPinCommandId, "Pin card to board", "pincard", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(RyuseiBoardEdgeCommandId, "Board dependency edge", "boardedge", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiBoardEdgeCommandId, "Board dependency edge", "blocks", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(RyuseiCriteriaOpenCommandId, "Acceptance criteria", "criteria", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RyuseiCriteriaOpenCommandId, "Acceptance criteria", "accept", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true),
        new MnemonicAssignment(UnreadCommandId, "Unread", "unread", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(SettingsCommandId, "Settings", "settings", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationCommandId, "Constellation", "constellation", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(DashboardCommandId, "Dashboard", "dashboard", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(RemapCommandId, "Remap mnemonics", "remap", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(WindowMenuCommandId, "Window commands", WindowMenuMnemonic, MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(WindowChatCommandId, "Focus chat", "wc", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(WindowIdeCommandId, "Focus IDE", "wi", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(WindowRailCommandId, "Focus GC list", "wr", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(WindowPanesCommandId, "Focus panes", "wp", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ThemeCommandPrefix + "void", "Void theme", _leader + "tv", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ThemeCommandPrefix + "graphite", "Graphite theme", _leader + "tg", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ThemeCommandPrefix + "paper", "Paper theme", _leader + "tp", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationBackCommandId, "Constellation: back to the previous focus", "starback", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationForwardCommandId, "Constellation: forward to the next focus", "starforward", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationZoomInCommandId, "Constellation: zoom in", "starzoomin", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationZoomOutCommandId, "Constellation: zoom out", "starzoomout", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
    };

    /// <summary>
    /// Mnemonics only the base shell may hold (doc 41 principles 5 and 6): <c>settings</c>, <c>unread</c> and the palette opener. A module
    /// cannot take one for another command; the shell wins that tie. Keyed by mnemonic, valued by the command that owns it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CoreMnemonics { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["settings"] = SettingsCommandId,
        ["unread"] = UnreadCommandId,
        ["palette"] = Bazaar.Client.Input.MnemonicTable.PaletteCommandId,
    };

    /// <summary>
    /// The names the which-key list gives the leader groups after a bare <c>Space</c> (doc 100 section 3.2), in the doc's order. A group
    /// with one command shows that command's title instead.
    /// </summary>
    public static IReadOnlyList<(char Key, string Name)> LeaderGroupNames { get; } =
    [
        ('g', "Go to a chat or pane"),
        ('w', "Window regions"),
        ('t', "Theme"),
    ];

    private static MnemonicAssignment Leader(string commandId, string title, string keys) =>
        new(commandId, title, _leader + keys, MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource, Alias: true);
}
