namespace Bazaar.Server.CodingWorkspace;

/// <summary>
/// The neutral <see cref="ICodingRepoNameRules"/>: a non-empty segment with no '/', no whitespace, no control characters and no NUL.
/// It accepts any other characters, so a forge with stricter rules registers its own rule.
/// </summary>
public sealed class DefaultCodingRepoNameRules : ICodingRepoNameRules
{
    /// <inheritdoc />
    public bool IsValidSegment(string? segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return false;
        }

        return !segment.Any(c => c == '/' || c == '\0' || char.IsWhiteSpace(c) || char.IsControl(c));
    }
}
