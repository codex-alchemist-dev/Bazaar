namespace Bazaar.Server.TalentPool;

/// <summary>
/// The named, fixed tool bundles an owner may approve with one device signature (doc 45 section 1.15a, doc 15 "Named tool bundles at hire", PROPOSED).
/// A bundle is an enumerated list shown to the owner, never a blanket approval: a template is covered only when its whole allowlist lies inside it.
/// Names only; this module grants nothing.
/// </summary>
public static class ToolBundleCatalog
{
    /// <summary>The id of the work-loop bundle.</summary>
    public const string WorkLoop = "work-loop";

    /// <summary>Board tools: move an own card, create a card.</summary>
    public static IReadOnlyList<string> WorkLoopBoardTools { get; } = ["kanban.transition", "kanban.create_task"];

    /// <summary>Scheduling tools (offered only when <c>Bazaar:Ryusei:ProjectId</c> is set, doc 38).</summary>
    public static IReadOnlyList<string> WorkLoopSchedulingTools { get; } = ["ryusei.schedule", "ryusei.list", "ryusei.pause", "ryusei.cancel"];

    /// <summary>Read-only coding tools.</summary>
    public static IReadOnlyList<string> WorkLoopCodeReadTools { get; } = ["read", "list", "glob", "search", "repo_map", "git_diff"];

    /// <summary>Coding tools that change the worktree or push a draft PR. <c>shell</c>, <c>review</c> and <c>subagent_spawn</c> are not in the bundle.</summary>
    public static IReadOnlyList<string> WorkLoopCodeWriteTools { get; } = ["edit", "patch", "run_checks", "git_commit", "git_push_draft_pr"];

    /// <summary>Chat tools: start a chat, ping teammates in a chat, hand a card over with a visible message (doc 93 section 10). Each posts an ordinary GC message.</summary>
    public static IReadOnlyList<string> WorkLoopChatTools { get; } = ["gc.start", "gc.ping", "kanban.hand_off"];

    /// <summary>Skill tools: load a skill the agent is granted (doc 99 section 3.3). Read-only; a skill without an owner grant answers "not found".</summary>
    public static IReadOnlyList<string> WorkLoopSkillTools { get; } = ["skills.load"];

    private static readonly IReadOnlyList<string> _workLoop =
        [.. WorkLoopBoardTools, .. WorkLoopChatTools, .. WorkLoopSchedulingTools, .. WorkLoopCodeReadTools, .. WorkLoopCodeWriteTools, .. WorkLoopSkillTools];

    /// <summary>The tools of a bundle, or null for an unknown id.</summary>
    public static IReadOnlyList<string>? ToolsOf(string bundleId) => string.Equals(bundleId, WorkLoop, StringComparison.Ordinal) ? _workLoop : null;

    /// <summary>Every bundle id.</summary>
    public static IReadOnlyList<string> Ids { get; } = [WorkLoop];

    /// <summary>True when every tool of <paramref name="allowlist"/> is in the bundle and the list is not empty.</summary>
    public static bool Covers(string bundleId, IReadOnlyList<string> allowlist) =>
        ToolsOf(bundleId) is { } tools && allowlist.Count > 0 && allowlist.All(t => tools.Contains(t, StringComparer.Ordinal));
}
