namespace Bazaar.Server.Rollout;

/// <summary>
/// The one rule for which ring an install is in for a release (doc 46 section 16.11; owner decision 2026-12-09: ring membership is Kodo's
/// assigner, and the rollout driver reads it through this port). The rule hashes the release id with the install id, so the same install is
/// in one ring for a given release and a new release reshuffles the fleet.
/// </summary>
public interface IRingMembership
{
    /// <summary>The ring word (canary, early or broad) the install is in for the release.</summary>
    string RingFor(string releaseId, string installId);
}
