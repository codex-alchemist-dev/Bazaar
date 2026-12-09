namespace Bazaar.Server.Rollout;

/// <summary>Kinds of <see cref="RolloutAlert"/>.</summary>
public static class RolloutAlertKinds
{
    /// <summary>A build halted. The owner and roles with release authority are told (doc 49 section 6).</summary>
    public const string Halted = "rollout.halted";

    /// <summary>A halted build resumed after an approval.</summary>
    public const string Resumed = "rollout.resumed";
}

/// <summary>
/// A rollout alert. Identifiers only, never free text: the release id, the ring, and the rule ids. An installed Broad-ring build is not rolled
/// back automatically; <see cref="ManualRollbackOffered"/> says the alert carries the manual-rollback offer (doc 49 section 6).
/// </summary>
/// <param name="Kind">One of <see cref="RolloutAlertKinds"/>.</param>
/// <param name="ReleaseId">The release id.</param>
/// <param name="Ring">The ring word.</param>
/// <param name="Reasons">Rule ids or the manual reason code.</param>
/// <param name="DecisionDigest">The digest of the halt decision, or null.</param>
/// <param name="ManualRollbackOffered">True when the halt happened in the broad ring.</param>
public sealed record RolloutAlert(string Kind, string ReleaseId, string Ring, IReadOnlyList<string> Reasons, string? DecisionDigest, bool ManualRollbackOffered);

/// <summary>Delivers rollout alerts to the owner's devices and the release route. A failure makes the driver retry on its next evaluation.</summary>
public interface IRolloutAlertSink
{
    /// <summary>Delivers one alert. Throw to report a failed delivery.</summary>
    ValueTask SendAsync(RolloutAlert alert, CancellationToken cancellationToken);
}
