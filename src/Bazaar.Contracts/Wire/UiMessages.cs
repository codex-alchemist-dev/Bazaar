namespace Bazaar.Contracts.Wire;

/// <summary>The size of the client's window, in device-independent pixels. A hint for choosing a variant set.</summary>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
public sealed record UiViewport(int Width, int Height);

/// <summary>
/// Request <c>ui.get</c> (doc 02, server-driven layout). The three fields are hints; the reply carries a variant for every
/// posture the server supports, so the client switches locally with no round trip (DECISIONS-LOG round 5, C27).
/// </summary>
/// <param name="DeviceClass">The device class, for example <c>windows</c>, <c>android</c> or <c>linux</c>.</param>
/// <param name="Viewport">The current window size.</param>
/// <param name="Posture">The current posture, for example <c>folded</c> or <c>unfolded</c>.</param>
[WirePayload(WireTypes.UiGet)]
public sealed record UiGet(string DeviceClass, UiViewport Viewport, string Posture);

/// <summary>
/// Announcement <c>ui.changed</c> (doc 02): the profile changed. The client calls <c>ui.get</c> when its cached revision is lower.
/// </summary>
/// <param name="Revision">The new profile revision.</param>
[WirePayload(WireTypes.UiChanged)]
public sealed record UiChanged(long Revision);

/// <summary>The theme the profile refers to. The theme file itself is served by revision (doc 27).</summary>
/// <param name="Name">Theme name.</param>
/// <param name="Revision">Theme revision.</param>
public sealed record UiThemeRef(string Name, long Revision);

/// <summary>
/// One node of a layout tree, flattened in depth-first order so no codec needs a recursive type (doc 02, UiProfile shape).
/// A container has <see cref="Container"/> (<c>split</c>, <c>stack</c>, <c>tabs</c> or <c>dock</c>); a leaf has
/// <see cref="PaneKind"/> and <see cref="PaneId"/>. An unknown container stacks its children; an unknown leaf is a
/// placeholder card (doc 27).
/// </summary>
/// <param name="Id">The node id, unique within one variant.</param>
/// <param name="ParentId">The parent node's id, or null for the root.</param>
/// <param name="Container">The container kind, or null for a leaf.</param>
/// <param name="PaneKind">The pane kind of a leaf, or null.</param>
/// <param name="PaneId">The pane id of a leaf, or null.</param>
public sealed record UiLayoutNode(int Id, int? ParentId, string? Container, string? PaneKind, string? PaneId);

/// <summary>The layout for one posture. <see cref="Posture"/> is a string, so an unknown value from a newer server is kept and never selected.</summary>
/// <param name="Posture"><c>folded</c>, <c>unfolded</c>, <c>half-open</c>, or the width-class fallback <c>compact</c>, <c>regular</c>, <c>wide</c>.</param>
/// <param name="Nodes">The tree, depth-first, root first.</param>
public sealed record UiVariant(string Posture, IReadOnlyList<UiLayoutNode> Nodes);

/// <summary>A start-screen widget (doc 28). <see cref="Config"/> is JSON text that the widget's own module reads.</summary>
/// <param name="Id">Widget id.</param>
/// <param name="Kind">Widget kind. An unknown kind renders a placeholder.</param>
/// <param name="Config">Widget configuration as JSON text, or null.</param>
public sealed record UiWidget(string Id, string Kind, string? Config);

/// <summary>A navigation entry.</summary>
/// <param name="Id">Entry id.</param>
/// <param name="Title">Display title.</param>
/// <param name="PaneKind">The pane the entry opens.</param>
public sealed record UiNavItem(string Id, string Title, string PaneKind);

/// <summary>A command-palette command the server contributes (doc 27, command registry).</summary>
/// <param name="Id">Command id.</param>
/// <param name="Title">Display title.</param>
/// <param name="Mnemonic">The mnemonic sequence, or null.</param>
/// <param name="Keywords">Fuzzy-search keywords.</param>
public sealed record UiCommand(string Id, string Title, string? Mnemonic, IReadOnlyList<string> Keywords);

/// <summary>One override or preference: a dotted settings key and its canonical string value (the <c>prefs.set</c> form).</summary>
/// <param name="Key">The dotted key.</param>
/// <param name="Value">The canonical string value.</param>
public sealed record UiSetting(string Key, string Value);

/// <summary>
/// The server-driven UI profile (doc 02, server-driven layout; DECISIONS-LOG round 5, C27). It never carries GC content, message
/// bodies or counters, so the client can cache it for an offline cold start (doc 27).
/// </summary>
/// <param name="Revision">Strictly increasing per person and device class.</param>
/// <param name="DeviceClass">The device class the profile was built for.</param>
/// <param name="Theme">The theme reference.</param>
/// <param name="Variants">One layout per posture the server supports.</param>
/// <param name="StartScreen">Start-screen widgets.</param>
/// <param name="Navigation">Navigation entries.</param>
/// <param name="Commands">Server-contributed palette commands.</param>
/// <param name="Overrides">Per-device layout and theme overrides, canonical string values.</param>
/// <param name="Preferences">The person's preferences, canonical string values (the <c>prefs.set</c> form).</param>
[WirePayload]
public sealed record UiProfile(
    long Revision,
    string DeviceClass,
    UiThemeRef Theme,
    IReadOnlyList<UiVariant> Variants,
    IReadOnlyList<UiWidget> StartScreen,
    IReadOnlyList<UiNavItem> Navigation,
    IReadOnlyList<UiCommand> Commands,
    IReadOnlyList<UiSetting> Overrides,
    IReadOnlyList<UiSetting> Preferences);
