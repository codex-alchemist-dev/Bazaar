using Bazaar.Server.Coding.Checks;

namespace Bazaar.Server.Verification;

/// <summary>The outcome of one command: the exit code is the one the runner observed, never one an agent reported.</summary>
public sealed record ProcessResult(int ExitCode, bool TimedOut, string Output);

/// <summary>
/// Seam for running external commands (git, the build, the tests). The gate never trusts an exit code it did not observe itself.
/// The implementation decides where the command runs; production composition supplies a confined one (doc 17 verification runs in a
/// fresh clone inside the dev sandbox, never in the agent's worktree).
/// </summary>
public interface IProcessRunner
{
    /// <summary>Runs <paramref name="executable"/> with <paramref name="arguments"/> and waits at most <paramref name="timeout"/>.</summary>
    /// <param name="environment">Extra environment variables for this one process, or null. The gate uses it to hand git a clone credential without putting it on the command line or in the clone's config.</param>
    Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default);
}

/// <summary>The server-run verification gate of doc 17 (Verification) and doc 34 (Verification gate): clean clone, build, then the rule checks.</summary>
public interface IVerificationGate
{
    /// <summary>Clones the head ref fresh, builds it and compares it with base. Never takes a result from the submitter.</summary>
    Task<GateReport> RunAsync(GateRequest request, CancellationToken ct = default);
}

/// <summary>
/// The pure rule checks of doc 17 Verification steps 2 to 4, shared by the server-run gate and by the agent-invoked <c>run_checks</c> tool so
/// that one implementation decides what a fake success or a dropped test count is.
/// </summary>
public interface IChangeRules
{
    /// <summary>Doc 17 step 4: new skip, ignore, explicit or <c>#if false</c>, removed test attributes or assertions.</summary>
    IReadOnlyList<FlagFinding> ScanForFakeSuccess(IReadOnlyList<ChangedFile> files);

    /// <summary>Doc 17 step 3: every changed test file needs a named reviewer.</summary>
    IReadOnlyList<FlagFinding> FlagTestFileChanges(IReadOnlyList<ChangedFile> files);

    /// <summary>Doc 17 step 2: a finding when <paramref name="headCount"/> is below <paramref name="baseCount"/> minus <paramref name="tolerance"/>, else null.</summary>
    FlagFinding? EvaluateTestCount(int baseCount, int headCount, int tolerance);

    /// <summary>True when the build exited zero, no count finding exists and every flag code is in <paramref name="allowedCodes"/>.</summary>
    bool Summarize(int? buildExitCode, IReadOnlyList<FlagFinding> flags, FlagFinding? countFinding, IReadOnlySet<string> allowedCodes);
}

/// <summary>A pull request to verify. The refs name commits in <see cref="RepoPath"/>, which can be a local path or a clone URL.</summary>
/// <param name="RepoPath">Where the gate clones from.</param>
/// <param name="BaseRef">The base branch or commit the head is compared with.</param>
/// <param name="HeadRef">The head ref or commit to check out.</param>
/// <param name="Number">The pull request number, for the log only.</param>
/// <param name="Credential">Read-only clone credential for <paramref name="RepoPath"/>, or null for a location that needs none.</param>
/// <param name="ExtraFetchRefs">Refs to fetch before checkout, for a head that no branch of the base repository names (a forge's pull request ref).</param>
/// <param name="PreflightFailure">Set when the request cannot run at all (for example no clone credential is available). The verifier then records an <c>error</c> run without cloning.</param>
public sealed record PullRequestVerificationRequest(
    string RepoPath,
    string BaseRef,
    string HeadRef,
    int? Number = null,
    CloneCredential? Credential = null,
    IReadOnlyList<string>? ExtraFetchRefs = null,
    string? PreflightFailure = null);

/// <summary>The recorded outcome of verifying a pull request.</summary>
/// <param name="CheckRunId">The id of the row written to <c>check_runs</c>.</param>
/// <param name="Commit">The head commit that was verified.</param>
/// <param name="Verdict">One of <c>pass</c>, <c>fail</c>, <c>error</c> (<c>CheckVerdict</c> in Bazaar.Contracts).</param>
/// <param name="Report">The gate's findings and observed command records.</param>
public sealed record PullRequestVerificationResult(Guid CheckRunId, string Commit, string Verdict, GateReport Report);

/// <summary>Verifies a pull request on the server and records a check run (doc 17: results go to check_runs, agent reports are data).</summary>
public interface IPullRequestVerifier
{
    /// <summary>Runs the gate and appends the check run. A gate that cannot finish is recorded as <c>error</c>, never as a pass.</summary>
    Task<PullRequestVerificationResult> VerifyAsync(PullRequestVerificationRequest request, CancellationToken ct = default);
}

/// <summary>A pull request that was opened or changed, as the forge adapter reports it.</summary>
/// <param name="RepoFullName">Forge name of the repository, for the log and the dedupe key.</param>
/// <param name="CloneLocation">Where the gate clones from. The adapter chooses it; it carries no credential.</param>
/// <param name="Number">The pull request number.</param>
/// <param name="BaseRef">The base branch name.</param>
/// <param name="HeadSha">The exact head commit to verify.</param>
/// <param name="ExtraFetchRefs">Refs to fetch so the head is present when no branch of the base repository names it, such as <c>refs/pull/N/head</c>.</param>
public sealed record PullRequestEvent(string RepoFullName, string CloneLocation, int Number, string BaseRef, string HeadSha, IReadOnlyList<string>? ExtraFetchRefs = null);

/// <summary>
/// Inbound port for forge adapters: tell verification that a pull request needs checking. It returns as soon as the work is queued; the
/// build runs in the background. Redelivery of the same head commit is harmless.
/// </summary>
public interface IPullRequestVerificationTrigger
{
    /// <summary>Queues verification of the event's head commit unless a check run for it already exists or is already queued.</summary>
    Task TriggerAsync(PullRequestEvent pullRequest, CancellationToken ct = default);
}

/// <summary>A read-only credential for cloning over HTTPS. The token is never logged, never put on a command line and never stored in the clone.</summary>
/// <param name="UrlPrefix">The URL prefix git sends the credential to, such as <c>https://github.com/</c>.</param>
/// <param name="Username">The user name the forge expects with an installation token.</param>
/// <param name="Token">The short-lived token.</param>
public sealed record CloneCredential(string UrlPrefix, string Username, string Token)
{
    /// <summary>Hides the token from logs and debugger output.</summary>
    public override string ToString() => $"CloneCredential({UrlPrefix}, {Username}, ***)";
}

/// <summary>The outcome of asking for a clone credential: a credential, or the reason none is available.</summary>
/// <param name="Credential">The credential, or null when unavailable.</param>
/// <param name="UnavailableReason">A short operator-facing reason when <paramref name="Credential"/> is null. It never carries a token.</param>
public sealed record CloneCredentialResult(CloneCredential? Credential, string? UnavailableReason = null)
{
    /// <summary>True when a credential is present.</summary>
    public bool IsAvailable => Credential is not null;

    /// <summary>A credential.</summary>
    public static CloneCredentialResult Available(CloneCredential credential) => new(credential);

    /// <summary>No credential, with the reason.</summary>
    public static CloneCredentialResult Unavailable(string reason) => new(null, reason);
}

/// <summary>
/// Supplies the clone credential for server-side verification (doc 17, Verification; credential rule PROPOSED). The forge adapter implements it.
/// A dedicated verifier principal holds the lease, never the pull request author's agent, so verification borrows no author authority.
/// </summary>
public interface IVerificationCloneAuth
{
    /// <summary>Returns a read-only credential for <paramref name="repoFullName"/>, or says why none is available. Never throws for a missing configuration.</summary>
    ValueTask<CloneCredentialResult> AcquireAsync(string repoFullName, CancellationToken ct = default);
}
