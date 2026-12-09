namespace Bazaar.Server.Rollout;

/// <summary>Fixed refusal words of a <see cref="RolloutResult"/>.</summary>
public static class RolloutRefusals
{
    /// <summary>The release id or version is not valid.</summary>
    public const string InvalidInput = "invalid_input";

    /// <summary>No record for the id.</summary>
    public const string NotFound = "not_found";

    /// <summary>The record is not in a status that allows the change.</summary>
    public const string WrongState = "wrong_state";

    /// <summary>The version was halted before and cannot be proposed again (doc 49 section 6).</summary>
    public const string VersionHalted = "version_halted";

    /// <summary>The record already exists.</summary>
    public const string AlreadyExists = "already_exists";

    /// <summary>Another writer changed the record first. Retry.</summary>
    public const string Conflict = "conflict";

    /// <summary>The store could not be reached.</summary>
    public const string StoreUnavailable = "store_unavailable";

    /// <summary>The resume needs an owner or delegated approval that is not given (pending, denied, timed out, or no gate composed).</summary>
    public const string ApprovalRequired = "approval_required";

    /// <summary>The halted record cannot resume (it was halted before it started).</summary>
    public const string NotResumable = "not_resumable";
}

/// <summary>The result of a driver call. A refusal changes nothing.</summary>
/// <param name="Record">The record after the call, or the unchanged one (null when none exists).</param>
/// <param name="Refusal">A word from <see cref="RolloutRefusals"/>, or null when the change was made.</param>
/// <param name="Detail">A fixed code with more, for example the approval gate's answer (<c>approval_pending</c>, <c>missing_control</c>); never free text.</param>
public sealed record RolloutResult(RolloutRecord? Record, string? Refusal, string? Detail = null)
{
    /// <summary>True when the change was made.</summary>
    public bool Applied => Refusal is null;
}

/// <summary>
/// The rollout driver's commands (doc 49 sections 6 and 7). Who may call each one is the caller's rule: this service does not check roles,
/// but resume needs an approval it requests itself.
/// </summary>
public interface IRolloutService
{
    /// <summary>Proposes a build on a channel (canary ring, status candidate). Refused for a version halted before.</summary>
    ValueTask<RolloutResult> ProposeAsync(string version, string channel, string actor, CancellationToken cancellationToken);

    /// <summary>Starts rolling a proposed build in the canary ring.</summary>
    ValueTask<RolloutResult> StartAsync(string releaseId, string actor, CancellationToken cancellationToken);

    /// <summary>Halts a rolling build by hand. The reason is an identifier-shaped word. Halting never touches an installed build.</summary>
    ValueTask<RolloutResult> HaltAsync(string releaseId, string actor, string reasonCode, CancellationToken cancellationToken);

    /// <summary>
    /// Resumes a halted build. Asks the owner approval gate with step-up for exactly the halt shown; until it is approved the call returns
    /// <see cref="RolloutRefusals.ApprovalRequired"/> and the build stays halted. Call again after the owner decides.
    /// </summary>
    /// <param name="releaseId">The halted build.</param>
    /// <param name="actor">The person asking.</param>
    /// <param name="grantedControls">The controls the actor holds; resume needs <c>kodo.runbook.approve</c>.</param>
    /// <param name="reasonCode">An identifier-shaped reason, recorded in the audit entry.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<RolloutResult> ResumeAsync(string releaseId, string actor, IReadOnlySet<string> grantedControls, string reasonCode, CancellationToken cancellationToken);

    /// <summary>
    /// The owner's override for a ring that holds on insufficient data (doc 46 section 16.6: the ring stays until the owner acts), such as the
    /// first build on a channel, which has no baseline. It clears the live ring as healthy and starts the next one; the probation must still be over.
    /// A halted build cannot advance. The caller checks the actor holds owner or delegated release authority.
    /// </summary>
    ValueTask<RolloutResult> AdvanceAsync(string releaseId, string actor, string reasonCode, CancellationToken cancellationToken);

    /// <summary>One record, or null.</summary>
    ValueTask<RolloutRecord?> GetAsync(string releaseId, CancellationToken cancellationToken);

    /// <summary>The newest records, at most <paramref name="limit"/>.</summary>
    ValueTask<IReadOnlyList<RolloutRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken);
}
