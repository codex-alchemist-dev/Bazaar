namespace Bazaar.Server.CredentialBroker;

/// <summary>What started a rotation.</summary>
public enum RotationTrigger
{
    /// <summary>The per-class schedule fell due.</summary>
    Scheduled,

    /// <summary>An operator or the owner asked for it.</summary>
    OnDemand,
}

/// <summary>How a rotation ended.</summary>
public enum RotationOutcome
{
    /// <summary>The new key passed its test call and the old one was retired.</summary>
    Rotated,

    /// <summary>The test call failed. The old key stays active and the failure is audited.</summary>
    TestCallFailed,

    /// <summary>The re-wrap or the retire step failed. The old key stays active.</summary>
    Failed,

    /// <summary>No secret class of that name is registered.</summary>
    UnknownClass,

    /// <summary>Rotation needs a store that is not there (no database). Nothing was rotated.</summary>
    Unavailable,

    /// <summary>
    /// The class needs the owner to upload a new key first (a manual-upload class such as the GitHub App key). Nothing was rotated, the old
    /// key stays active, and the next run picks up the uploaded key.
    /// </summary>
    WaitingForUpload,
}

/// <summary>
/// Thrown by a rotation class from <see cref="IRotatableSecretClass.RewrapAsync"/> when it cannot continue until the owner uploads a new key.
/// The broker reports <see cref="RotationOutcome.WaitingForUpload"/> and the old key stays active. The message is secret-free.
/// </summary>
public sealed class RotationWaitingForUploadException(string message) : InvalidOperationException(message);

/// <summary>The result of one rotation attempt. The detail is secret-free.</summary>
/// <param name="Class">The secret class.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Detail">A short secret-free detail.</param>
public sealed record RotationResult(string Class, RotationOutcome Outcome, string Detail);

/// <summary>
/// One class of secret that can be rotated (provider keys, GitHub App keys, the key-encryption key, and so on). The real implementations
/// plug in later; the broker only drives the steps. A rotation re-wraps the data-encryption keys and never re-encrypts rows (doc 14).
/// </summary>
public interface IRotatableSecretClass
{
    /// <summary>The class name, which is also its setting key segment (<c>Bazaar:CredentialBroker:Rotation:&lt;class&gt;:IntervalHours</c>).</summary>
    string Name { get; }

    /// <summary>Stage 1: creates the new key and re-wraps under it. The old key stays active. Returns an opaque candidate id.</summary>
    Task<string> RewrapAsync(CancellationToken ct);

    /// <summary>Stage 2: a test call with the new key. Returns false (or throws) when the new key does not work.</summary>
    Task<bool> TestCallAsync(string candidate, CancellationToken ct);

    /// <summary>Stage 3 (only after a passing test call): makes the new key the active one and retires the old one.</summary>
    Task RetireOldAsync(string candidate, CancellationToken ct);

    /// <summary>Drops the candidate. The old key is untouched.</summary>
    Task DiscardAsync(string candidate, CancellationToken ct);
}

/// <summary>Remembers when each class was last rotated, so the schedule survives a restart. Fails closed: with no store it throws.</summary>
public interface IRotationStateStore
{
    /// <summary>When the class was last rotated successfully, or null if never.</summary>
    Task<DateTimeOffset?> GetLastRotatedAsync(string secretClass, CancellationToken ct = default);

    /// <summary>Records a successful rotation.</summary>
    Task SetLastRotatedAsync(string secretClass, DateTimeOffset at, CancellationToken ct = default);
}

/// <summary>Rotates secret classes, on schedule and on demand. Every step is audited.</summary>
public interface ICredentialRotationService
{
    /// <summary>Rotates one class now.</summary>
    Task<RotationResult> RotateAsync(string secretClass, RotationTrigger trigger, CancellationToken ct = default);

    /// <summary>Rotates every class whose interval has passed. Returns the attempts made.</summary>
    Task<IReadOnlyList<RotationResult>> RunDueAsync(CancellationToken ct = default);
}
