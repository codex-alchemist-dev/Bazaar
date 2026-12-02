using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Shrink-only guard: each shared concept (lease/retry queue, circuit breaker, self-check runner, health rollup, update decision,
/// module manifest, Postgres test fixture) has one owning module (docs/design/85; DECISIONS-LOG). A second implementation outside the
/// owner fails unless it is listed in <c>concept-owners-baseline.txt</c>, which only shrinks.
/// </summary>
public sealed class ConceptOwnerTests
{
    private sealed record Concept(string Name, string OwnerPrefix, Regex Pattern);

    private static IEnumerable<string> DataLines(string file) =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, "tests/Bazaar.Architecture.Tests", file))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'));

    private static List<Concept> Concepts() =>
        DataLines("concept-owners.txt").Select(l =>
        {
            var p = l.Split('|', 3, StringSplitOptions.TrimEntries);
            return new Concept(p[0], p[1], new Regex(p[2], RegexOptions.CultureInvariant));
        }).ToList();

    private static IEnumerable<(string Path, string Text)> Sources()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        var external = Path.Combine(RepoPaths.Root, "external");
        var dirs = new List<string> { src };
        if (Directory.Exists(external))
        {
            dirs.AddRange(Directory.EnumerateDirectories(external).Select(d => Path.Combine(d, "src")));
        }

        return ArchitectureRules.SourceFiles(dirs).Select(s => (s.Path.Replace('\\', '/'), s.Text));
    }

    /// <summary>Concept and path of each source file that implements a concept outside its owner.</summary>
    internal static IEnumerable<string> SecondImplementations(IReadOnlyCollection<(string Path, string Text)> sources, IEnumerable<(string Name, string OwnerPrefix, Regex Pattern)> concepts) =>
        concepts.SelectMany(c => sources
                .Where(s => !s.Path.StartsWith(c.OwnerPrefix, StringComparison.Ordinal) && c.Pattern.IsMatch(s.Text))
                .Select(s => $"{c.Name} | {s.Path}"))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static List<string> Found() =>
        SecondImplementations(Sources().ToList(), Concepts().Select(c => (c.Name, c.OwnerPrefix, c.Pattern))).ToList();

    private static HashSet<string> Baseline() =>
        DataLines("concept-owners-baseline.txt")
            .Select(l => string.Join(" | ", l.Split('|', 2, StringSplitOptions.TrimEntries)))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void No_new_second_implementation_of_a_concept() =>
        Assert.Empty(Found().Where(f => !Baseline().Contains(f)).ToArray());

    [Fact]
    public void Concept_owner_baseline_has_no_stale_entries()
    {
        var found = Found().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !found.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from concept-owners-baseline.txt (no longer a second implementation):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Every_owner_prefix_exists()
    {
        foreach (var c in Concepts())
        {
            Assert.True(Directory.Exists(Path.Combine(RepoPaths.Root, c.OwnerPrefix)), $"Owner path for '{c.Name}' is missing: {c.OwnerPrefix}");
        }
    }

    [Fact]
    public void Predicate_flags_a_match_outside_the_owner_only()
    {
        var concept = ("x", "own/", new Regex(@"\bclass\s+Foo\b"));
        Assert.Equal(["x | other/A.cs"], SecondImplementations(
            [("own/A.cs", "class Foo {}"), ("other/A.cs", "class Foo {}"), ("other/B.cs", "class Bar {}")], [concept]).ToArray());
    }
}
