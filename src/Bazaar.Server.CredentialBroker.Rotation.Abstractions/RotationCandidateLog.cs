namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>Where a staged rotation candidate stands (doc 48 section 10, <c>broker_rotation_candidate</c>).</summary>
public enum RotationCandidateState
{
    /// <summary>The candidate exists and is not yet proven. A restart finishes or rolls it back.</summary>
    Staged,

    /// <summary>The test call is running or has run without a recorded result.</summary>
    Testing,

    /// <summary>The candidate passed and replaced the old key.</summary>
    Activated,

    /// <summary>The candidate was dropped and the old key is the active one.</summary>
    Discarded,
}

/// <summary>
/// One recorded candidate. It never holds a secret value: <see cref="Detail"/> is a short secret-free note (for example the KEK provider
/// kind of a candidate KEK, or "waiting for upload").
/// </summary>
/// <param name="Class">The rotation class name.</param>
/// <param name="CandidateId">The candidate id the class works with (opaque; an <c>upload:&lt;agent&gt;</c> id marks a pending manual upload).</param>
/// <param name="State">The current state.</param>
/// <param name="Detail">A secret-free note, or null.</param>
/// <param name="CreatedAt">When the candidate was first recorded.</param>
/// <param name="UpdatedAt">When its state last changed.</param>
public sealed record RotationCandidate(string Class, string CandidateId, RotationCandidateState State, string? Detail, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>
/// The durable record of staged candidates, so a restart finishes or rolls back a rotation instead of forgetting it. Fails closed: with no
/// database the default throws <c>PartUnavailableException</c> and the class does not start a rotation it could lose.
/// </summary>
public interface IRotationCandidateLog
{
    /// <summary>Records (or moves) a candidate to a state. Idempotent. The detail never holds a secret.</summary>
    Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct);

    /// <summary>The candidates of the class that are <see cref="RotationCandidateState.Staged"/> or <see cref="RotationCandidateState.Testing"/>, oldest first.</summary>
    Task<IReadOnlyList<RotationCandidate>> ListOpenAsync(string rotationClass, CancellationToken ct);

    /// <summary>The most recently <see cref="RotationCandidateState.Activated"/> candidate of the class, or null when none was activated.</summary>
    Task<RotationCandidate?> GetLatestActivatedAsync(string rotationClass, CancellationToken ct);
}

/// <summary>
/// An optional extra of a rotation class: after a restart it finishes or rolls back whatever the <see cref="IRotationCandidateLog"/> still
/// shows open. Called at host start and at the start of the next run. Never leaves a candidate forgotten.
/// </summary>
public interface IRecoverableRotationClass
{
    /// <summary>Finishes or rolls back every open candidate of the class. Returns how many were handled.</summary>
    Task<int> RecoverAsync(CancellationToken ct);
}
