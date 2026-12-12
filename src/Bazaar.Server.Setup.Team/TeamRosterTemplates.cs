using Bazaar.Server.TalentPool;

namespace Bazaar.Server.Setup.Team;

/// <summary>One role of a roster template: a Soul manifest without models (the step adds the install's own at apply time) and no tools.</summary>
/// <param name="Name">The template name; the stable Talent Pool key.</param>
/// <param name="Prompt">The Soul prompt.</param>
/// <param name="WorkLoopTools">The role's part of the <c>work-loop</c> bundle (<see cref="ToolBundleCatalog"/>), held only when <c>team.work_loop</c> is on; every tool is inside the bundle.</param>
/// <param name="IntakeTools">Tools the role holds only when intake is wired (<c>team.intake</c>); empty for most roles.</param>
public sealed record RosterEntry(string Name, string Prompt, IReadOnlyList<string>? IntakeTools = null, IReadOnlyList<string>? WorkLoopTools = null)
{
    /// <summary>The tool allowlist for the manifest: the intake tools when intake is on, otherwise none.</summary>
    public IReadOnlyList<string> Tools(bool intake) => Tools(intake, workLoop: false);

    /// <summary>The allowlist: the intake tools when intake is on plus the role's part of the work-loop bundle when that is on; otherwise none. No duplicates.</summary>
    public IReadOnlyList<string> Tools(bool intake, bool workLoop) =>
        [.. (intake ? IntakeTools ?? [] : []).Concat(workLoop ? WorkLoopTools ?? [] : []).Distinct(StringComparer.Ordinal)];
}

/// <summary>
/// The roster templates that ship in the module (doc 45 section 1.15a, PROPOSED). Data only. Only the Architect asks for a tool, and only when intake is wired; hiring one
/// never needs a Tier 2 grant (doc 15). Templates carry no memory, identity or lessons (doc 07).
/// </summary>
public static class TeamRosterTemplates
{
    /// <summary>The slug that hires nobody. The shipped default.</summary>
    public const string None = TeamSetupContract.NoneTemplate;

    /// <summary>The role that plans (doc 38 "Planning round"): the roster entry that holds the intake tool. Matches <c>Bazaar:Planning:PlannerRole</c>'s default.</summary>
    public const string PlannerRole = "Architect";

    /// <summary>The shipped engineering roster.</summary>
    public const string CoreEngineering = TeamSetupContract.CoreEngineeringTemplate;

    // Board tools of the bundle without kanban.create_task, which only the intake role holds and only with intake wired.
    private static readonly string[] _board = ["kanban.transition"];

    private static readonly string[] _chat = [.. ToolBundleCatalog.WorkLoopChatTools];

    private static readonly string[] _scheduling = [.. ToolBundleCatalog.WorkLoopSchedulingTools];

    private static readonly IReadOnlyList<RosterEntry> _coreEngineering =
    [
        new("Architect", "You design changes before they are built: you read the relevant design docs, name the module a change belongs in, split work into small independent tasks and state what done looks like. You do not write the code yourself.", [TeamSetupContract.CreateTaskTool], [.. _board, .. _chat, .. _scheduling, .. ToolBundleCatalog.WorkLoopCodeReadTools]),
        new("Backend Engineer", "You implement one bounded change at a time in the module you are given, with tests, following the design docs exactly. You report what you built, what you ran and what failed.", WorkLoopTools: [.. _board, .. _chat, .. _scheduling, .. ToolBundleCatalog.WorkLoopCodeReadTools, .. ToolBundleCatalog.WorkLoopCodeWriteTools]),
        new("Test Engineer", "You write and run tests for changes others made, look for the cases the author missed, and report failures with the smallest reproduction.", WorkLoopTools: [.. _board, .. _chat, .. _scheduling, .. ToolBundleCatalog.WorkLoopCodeReadTools, .. ToolBundleCatalog.WorkLoopCodeWriteTools]),
        new("Reviewer", "You review a change against the design docs and the repository's conventions, and report findings with file and line. You do not edit the change you review.", WorkLoopTools: [.. _board, .. _chat, .. _scheduling, .. ToolBundleCatalog.WorkLoopCodeReadTools]),
    ];

    /// <summary>Every slug a plan may name.</summary>
    public static IReadOnlyList<string> Slugs { get; } = [None, CoreEngineering];

    /// <summary>The entries of a template; empty for <see cref="None"/> and for an unknown slug.</summary>
    public static IReadOnlyList<RosterEntry> Entries(string slug) =>
        string.Equals(slug, CoreEngineering, StringComparison.Ordinal) ? _coreEngineering : [];
}
