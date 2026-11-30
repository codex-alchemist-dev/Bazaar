using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Embedded SQL migrations are ordered by their number within one folder, so two files with the same number in one folder are a
/// merge collision: one of them runs in an order nobody chose. A migration that is already applied is never renumbered; the later
/// one takes the next free number.
/// </summary>
public sealed partial class MigrationNumberTests
{
    [GeneratedRegex(@"^(?<n>\d{4})_.+\.sql$", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered();

    [Fact]
    public void No_migration_folder_has_two_files_with_the_same_number()
    {
        var offenders = new List<string>();
        foreach (var folder in Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.sql", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .GroupBy(Path.GetDirectoryName))
        {
            foreach (var group in folder.Select(f => (File: Path.GetFileName(f), Match: Numbered().Match(Path.GetFileName(f))))
                         .Where(x => x.Match.Success)
                         .GroupBy(x => x.Match.Groups["n"].Value)
                         .Where(g => g.Count() > 1))
            {
                offenders.Add($"{Path.GetRelativePath(RepoPaths.Root, folder.Key!)}: {string.Join(", ", group.Select(x => x.File))}");
            }
        }

        Assert.True(offenders.Count == 0, "Duplicate migration numbers (renumber the later file to the next free number):\n" + string.Join('\n', offenders));
    }
}
