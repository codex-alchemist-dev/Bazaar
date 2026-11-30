using Bazaar.Server.Coding.Checks;

namespace Bazaar.Server.Verification;

public enum GateCheckKind
{
    CleanBuild,
    TestCount,
    TestEdits,
    Skips,
    RuntimeSkips,
    Timeouts,
    UiChange,
    BehaviourChange,

    /// <summary>A test or assertion was removed (doc 17 step 4).</summary>
    FakeSuccess,
}

public enum GateSeverity
{
    Pass,
    Warning,
    Fail,
}

public sealed record GateFinding(GateCheckKind Check, GateSeverity Severity, string Message);

/// <summary>One command the gate (or an agent) ran. <see cref="RecordedSuccess"/> is what the log claims.</summary>
public sealed record CommandRecord(string Command, int ExitCode, bool TimedOut, bool RecordedSuccess, string Output = "");

public sealed record GateRequest(
    string RepoPath,
    string BaseRef,
    string HeadRef,
    string WorkDirectory,
    string BuildExecutable,
    IReadOnlyList<string> BuildArguments,
    TimeSpan BuildTimeout,
    bool ReviewerApprovedTestEdits = false,
    IReadOnlyList<CommandRecord>? SubmittedCommandLog = null,
    CloneCredential? Credential = null,
    IReadOnlyList<string>? ExtraFetchRefs = null);

/// <param name="Findings">One finding per check, pass or not.</param>
/// <param name="Commands">Every command the gate ran, with the exit code it observed.</param>
/// <param name="BaseTestCount">Tests found at the base commit.</param>
/// <param name="HeadTestCount">Tests found at the head commit.</param>
/// <param name="BaseSkipCount">Skip sites found at the base commit.</param>
/// <param name="HeadSkipCount">Skip sites found at the head commit.</param>
/// <param name="BaseCommit">The base commit the refs resolved to. Empty when the report was built by hand.</param>
/// <param name="HeadCommit">The head commit that was built. Empty when the report was built by hand.</param>
/// <param name="Flags">The rule findings (fake success, test-file changes) behind the failed or warned checks, as flag codes for <c>check_runs</c>.</param>
public sealed record GateReport(
    IReadOnlyList<GateFinding> Findings,
    IReadOnlyList<CommandRecord> Commands,
    int BaseTestCount,
    int HeadTestCount,
    int BaseSkipCount = 0,
    int HeadSkipCount = 0,
    string BaseCommit = "",
    string HeadCommit = "",
    IReadOnlyList<FlagFinding>? Flags = null)
{
    /// <summary>The gate passes only when no finding is a Fail. Warnings do not gate.</summary>
    public bool Passed => Findings.All(f => f.Severity != GateSeverity.Fail);

    public IEnumerable<GateFinding> Failures => Findings.Where(f => f.Severity == GateSeverity.Fail);
}
