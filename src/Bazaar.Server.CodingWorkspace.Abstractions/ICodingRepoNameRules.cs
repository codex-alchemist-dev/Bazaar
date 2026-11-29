namespace Bazaar.Server.CodingWorkspace;

/// <summary>
/// Port: decides whether one owner or name segment of a repository is acceptable. The neutral default
/// (<c>DefaultCodingRepoNameRules</c>) names no forge; a provider module supplies its own character rules.
/// </summary>
public interface ICodingRepoNameRules
{
    /// <summary>True when <paramref name="segment"/> is an acceptable owner or name.</summary>
    bool IsValidSegment(string? segment);
}
