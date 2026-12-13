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
        new MnemonicAssignment(ConstellationBackCommandId, "Constellation: back to the previous focus", "starback", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationForwardCommandId, "Constellation: forward to the next focus", "starforward", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationZoomInCommandId, "Constellation: zoom in", "starzoomin", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
        new MnemonicAssignment(ConstellationZoomOutCommandId, "Constellation: zoom out", "starzoomout", MnemonicTier.BuiltIn, MnemonicAssignment.BuiltInSource),
    };
}
