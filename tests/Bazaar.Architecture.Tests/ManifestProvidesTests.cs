namespace Bazaar.Architecture.Tests;

/// <summary>
/// A <c>ComponentManifest</c> lists the contracts it provides (<c>Provides</c>). A contract name has one owner: two src projects that
/// both declare the same <c>Provides</c> name are a violation, because the kernel would not know which one to start. The offenders
/// are listed in <c>duplicate-provides-baseline.txt</c>. The baseline only shrinks: a new duplicate fails, and a listed contract that
/// no longer has two providers fails until its line is removed.
/// </summary>
public sealed class ManifestProvidesTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/duplicate-provides-baseline.txt";

    /// <summary>The distinct projects that provide each contract name, in claim order.</summary>
    internal static Dictionary<string, List<string>> ProvidersByContract(IEnumerable<(string Project, string Contract)> claims)
    {
        var providers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (project, contract) in claims)
        {
            if (!providers.TryGetValue(contract, out var list))
            {
                list = [];
                providers[contract] = list;
            }

            if (!list.Contains(project, StringComparer.Ordinal))
            {
                list.Add(project);
            }
        }

        return providers;
    }

    /// <summary>The contracts that more than one project provides, with their providers, in contract-name order.</summary>
    internal static Dictionary<string, List<string>> DuplicateProviders(IEnumerable<(string Project, string Contract)> claims) =>
        ProvidersByContract(claims).Where(kv => kv.Value.Count > 1).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<(string Project, string Contract)> CurrentClaims() =>
        ComponentManifestScan.ProvidesClaims(
            ArchitectureRules.SourceFiles(
                Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                    .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
            .Where(s => !SingleOwnerSeamTests.IsTestPath(s.Path)));

    private static Dictionary<string, List<string>> CurrentDuplicates() => DuplicateProviders(CurrentClaims());

    /// <summary>A contract provided by a second project is a new violation unless its name is already in the baseline.</summary>
    [Fact]
    public void No_new_duplicate_provides_contract()
    {
        var baseline = Baseline();
        var added = CurrentDuplicates().Where(kv => !baseline.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToArray();

        Assert.True(
            added.Length == 0,
            "Each Provides contract name must have one owner. Remove the duplicate from one manifest, or rename the contract. Contracts "
            + "provided by more than one project:\n"
            + string.Join('\n', added.Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}")));
    }

    /// <summary>The baseline must only shrink. A listed contract with at most one provider needs its line removed.</summary>
    [Fact]
    public void Duplicate_provides_baseline_has_no_stale_entries()
    {
        var current = CurrentDuplicates().Keys.ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/duplicate-provides-baseline.txt (no longer provided twice):\n"
            + string.Join('\n', stale));
    }

    /// <summary>Seeded self-check: a contract with two providers is reported with both, a repeat from one project is not a duplicate, and manifest text is read.</summary>
    [Fact]
    public void Seeded_predicate_flags_second_provider_and_reads_manifests()
    {
        var claims = new (string Project, string Contract)[]
        {
            ("Bazaar.Server.A", "storage:one"),
            ("Bazaar.Server.B", "storage:one"),
            ("Bazaar.Server.A", "storage:two"),
            ("Bazaar.Server.A", "storage:two"),
            ("Bazaar.Server.C", "storage:three"),
        };

        var duplicates = DuplicateProviders(claims);
        Assert.Equal(["storage:one"], duplicates.Keys.ToArray());
        Assert.Equal(["Bazaar.Server.A", "Bazaar.Server.B"], duplicates["storage:one"]);

        const string text = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "seeded",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:seeded", "storage:one", "gateway:adapter:" + WireName],
                EnabledByDefault: false);
            """;
        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Server.Seeded/SeededComponent.cs", text),
            ("src/Bazaar.Server.Other/OtherComponent.cs", "public sealed class Other { public const string P = \"storage:one\"; }"),
        };

        Assert.Equal(["feature:seeded", "storage:one"], ComponentManifestScan.ProvidesClaims(sources).Where(c => c.Project == "Bazaar.Server.Seeded").Select(c => c.Contract).ToArray());
        Assert.Equal(["Bazaar.Server.Seeded"], ComponentManifestScan.OptionalProjects(sources).ToArray());
    }
}
