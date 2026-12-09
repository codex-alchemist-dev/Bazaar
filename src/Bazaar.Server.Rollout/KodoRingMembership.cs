using Cdax.Kodo.Rings;

namespace Bazaar.Server.Rollout;

/// <summary>
/// The shipped <see cref="IRingMembership"/>: Kodo's <see cref="ReleaseRingAssigner"/> with the operator's ring sizes. A stable hash of the
/// release id and the install id, so every caller agrees and nothing is stored.
/// </summary>
public sealed class KodoRingMembership(RolloutOptions options) : IRingMembership
{
    /// <inheritdoc />
    public string RingFor(string releaseId, string installId) =>
        RolloutMapping.Word(RolloutMapping.FromKodo(ReleaseRingAssigner.RingFor(releaseId, installId, options.Rings)));
}
