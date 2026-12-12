namespace Bazaar.Skills;

/// <summary>
/// The size ceilings for one skill (doc 99 section 3.1; settings <c>skills.max_skill_bytes</c>, <c>skills.max_file_bytes</c>, <c>skills.max_files</c>).
/// The defaults are placeholders until real skills are measured.
/// </summary>
public sealed record SkillCeilings(long MaxSkillBytes = 262_144, long MaxFileBytes = 65_536, int MaxFiles = 64)
{
    /// <summary>The first ceiling the files break, or null when they are within all of them.</summary>
    public string? Violation(IReadOnlyList<SkillFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count > MaxFiles)
        {
            return "too_many_files";
        }

        long total = 0;
        foreach (var file in files)
        {
            if (file.Content.LongLength > MaxFileBytes)
            {
                return "file_too_large";
            }

            total += file.Content.LongLength;
        }

        return total > MaxSkillBytes ? "skill_too_large" : null;
    }
}
