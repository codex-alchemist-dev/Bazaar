using Bazaar.RyuseiFuda.Kanban.Data;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Bounds on an acceptance list (doc 12, "Acceptance contract and verifier-only pass flags", PROPOSED).</summary>
public static class AcceptanceLimits
{
    /// <summary>Most criteria one task may carry.</summary>
    public const int MaxCriteriaPerTask = 50;

    /// <summary>Longest criterion text or step, in characters.</summary>
    public const int MaxTextLength = 1000;

    /// <summary>Most steps one criterion may list.</summary>
    public const int MaxSteps = 20;

    /// <summary>The text of a criterion or step is usable: not blank, no NUL, within <see cref="MaxTextLength"/>.</summary>
    public static bool IsUsable(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= MaxTextLength && !text.Contains('\0', StringComparison.Ordinal);
}

/// <summary>One criterion to add to a task: what must hold, the steps that show it, and who normally verifies it.</summary>
public sealed record AcceptanceCriterionSpec(string Text, IReadOnlyList<string> Steps, AcceptanceVerifier VerifiedBy = AcceptanceVerifier.Gate)
{
    /// <summary>True when the text, every step and the step count are within <see cref="AcceptanceLimits"/>.</summary>
    public bool IsValid() =>
        AcceptanceLimits.IsUsable(Text) && Steps is not null && Steps.Count <= AcceptanceLimits.MaxSteps && Steps.All(AcceptanceLimits.IsUsable);
}

/// <summary>A stored criterion with its pass flag. <see cref="Passes"/> is read from the append-only pass row, never from a column an agent can write.</summary>
public sealed record AcceptanceCriterion(
    Guid Id,
    Guid TaskId,
    int Position,
    string Text,
    IReadOnlyList<string> Steps,
    AcceptanceVerifier VerifiedBy,
    string CreatedBy,
    bool Passes,
    string? PassedBy,
    Guid? CheckRunId,
    DateTimeOffset? PassedAt);

public enum AddCriteriaStatus
{
    Added,
    UnknownTask,

    /// <summary>The actor is the task's assignee (who may not write the list), or an agent that is not allowed to plan. Nothing changed.</summary>
    NotAuthorised,

    /// <summary>The task is past Ready. The list is agreed before coding. Nothing changed.</summary>
    WorkStarted,

    /// <summary>Empty list, or a criterion outside <see cref="AcceptanceLimits"/>. Nothing changed.</summary>
    Invalid,

    /// <summary>The list would pass <see cref="AcceptanceLimits.MaxCriteriaPerTask"/>. Nothing changed.</summary>
    TooMany,
}

/// <summary>Result of adding criteria. <see cref="CriterionIds"/> is set only when <see cref="AddCriteriaStatus.Added"/>.</summary>
public sealed record AddCriteriaResult(AddCriteriaStatus Status, IReadOnlyList<Guid> CriterionIds)
{
    public static AddCriteriaResult Of(AddCriteriaStatus status) => new(status, []);
}

public enum CriterionPassStatus
{
    Passed,

    /// <summary>The criterion already shows a pass. Nothing changed, so a redelivered verdict is safe.</summary>
    AlreadyPassed,

    /// <summary>No such task, or the criterion belongs to another task.</summary>
    UnknownCriterion,

    /// <summary>Only the system verifier (with a check run) or a named reviewer sets a pass. The assignee never does.</summary>
    NotAuthorised,

    /// <summary>A pass is set only while the task is In progress or in Review.</summary>
    TaskNotActive,

    /// <summary>The system verifier named no check run, or the run is not a recorded pass.</summary>
    CheckRunNotPassing,
}

/// <summary>Result of setting one criterion's pass flag.</summary>
public sealed record CriterionPassResult(CriterionPassStatus Status);
