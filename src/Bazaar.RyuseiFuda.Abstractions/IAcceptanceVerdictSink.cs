namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Who normally verifies an acceptance criterion (doc 12, "Acceptance contract and verifier-only pass flags", PROPOSED).</summary>
public enum AcceptanceVerifier
{
    /// <summary>The server verification gate: a passing check run on a pull request linked to the task sets the pass.</summary>
    Gate,

    /// <summary>A named reviewer sets the pass by hand.</summary>
    Reviewer,
}

/// <summary>What the server verifier tells the task service about a recorded check run. The service reads the verdict, never an agent's report.</summary>
/// <param name="PullRequestRef">The pull request the run verified, as <c>owner/repo#number</c>, the form a task's <c>pr</c> link takes.</param>
/// <param name="CheckRunId">The id of the <c>check_runs</c> row the verifier wrote.</param>
/// <param name="Verdict">The run's verdict (<c>pass</c>, <c>fail</c> or <c>error</c>). Only <c>pass</c> sets a flag.</param>
public sealed record VerifiedCheckRun(string PullRequestRef, Guid CheckRunId, string Verdict);

/// <summary>Result of <see cref="IAcceptanceVerdictSink.RecordCheckRunAsync"/>.</summary>
/// <param name="TasksTouched">Tasks linked to the pull request that had at least one unpassed gate criterion.</param>
/// <param name="CriteriaPassed">Criteria whose pass flag this call set.</param>
public sealed record AcceptanceVerdictResult(int TasksTouched, int CriteriaPassed);

/// <summary>
/// The only inbound path for the server verifier (doc 34, "Verification gate") into the acceptance criteria of doc 12. Agent tools do not
/// receive this interface: an agent's self-report never sets a pass flag. A check run that did not pass sets nothing.
/// </summary>
public interface IAcceptanceVerdictSink
{
    /// <summary>
    /// Sets the pass flag of every unpassed gate criterion on each task linked to the run's pull request, when the verdict is
    /// <c>pass</c> and the check run exists in <c>check_runs</c> with that verdict. Safe to call again for the same run.
    /// </summary>
    Task<AcceptanceVerdictResult> RecordCheckRunAsync(VerifiedCheckRun run, CancellationToken ct = default);
}
