namespace Bazaar.Architecture.Tests;

/// <summary>
/// The git split (doc 52, "Neutral Git module and LibGit2 provider"). Only the LibGit2 providers may reference LibGit2Sharp.
/// The pending list is a ratchet: each entry names a project that still references it directly. An entry is removed in the
/// PR that removes the reference, and nothing new may be added.
/// </summary>
public class GitSplitTests
{
    private static readonly string[] _libGit2Providers = ["Bazaar.Server.Git.LibGit2", "Bazaar.Server.Vault.Git"];

    private static readonly string[] _pendingLibGit2Leaks =
    [
        "Bazaar.Server.Git",
        "Bazaar.Server.GitHub",
        "Bazaar.Server.Setup.Constitution",
    ];

    [Fact]
    public void Only_the_libgit2_providers_and_the_pending_list_reference_LibGit2Sharp()
    {
        var referencing = SourceProjectsReferencingLibGit2().ToHashSet(StringComparer.Ordinal);

        var unexpected = referencing.Except(_libGit2Providers).Except(_pendingLibGit2Leaks).ToArray();
        Assert.True(unexpected.Length == 0, "LibGit2Sharp must stay in the LibGit2 providers. New references: " + string.Join(", ", unexpected));
    }

    [Fact]
    public void The_pending_list_names_only_projects_that_still_reference_LibGit2Sharp()
    {
        var referencing = SourceProjectsReferencingLibGit2().ToHashSet(StringComparer.Ordinal);

        var stale = _pendingLibGit2Leaks.Where(name => !referencing.Contains(name)).ToArray();
        Assert.True(stale.Length == 0, "Remove these from the pending list; they no longer reference LibGit2Sharp: " + string.Join(", ", stale));
    }

    private static IEnumerable<string> SourceProjectsReferencingLibGit2()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        foreach (var csproj in Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories))
        {
            if (csproj.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || csproj.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            if (File.ReadAllText(csproj).Contains("\"LibGit2Sharp\"", StringComparison.Ordinal))
            {
                yield return Path.GetFileNameWithoutExtension(csproj);
            }
        }
    }
}
