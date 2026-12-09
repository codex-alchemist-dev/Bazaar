using Bazaar.Degradation;

namespace Bazaar.Server.CredentialBroker.Rotation;

/// <summary>
/// <see cref="IRotationCandidateLog"/> for a host with no database (owner, 2026-12-06: no in-memory fallback). Every call throws
/// <see cref="PartUnavailableException"/>, so a rotation class that needs the log refuses to stage a candidate it could lose.
/// </summary>
public sealed class UnavailableRotationCandidateLog(DegradedPart part) : IRotationCandidateLog
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public Task RecordAsync(string rotationClass, string candidateId, RotationCandidateState state, string? detail, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<IReadOnlyList<RotationCandidate>> ListOpenAsync(string rotationClass, CancellationToken ct) =>
        Task.FromException<IReadOnlyList<RotationCandidate>>(new PartUnavailableException(Part));

    /// <inheritdoc />
    public Task<RotationCandidate?> GetLatestActivatedAsync(string rotationClass, CancellationToken ct) =>
        Task.FromException<RotationCandidate?>(new PartUnavailableException(Part));
}
