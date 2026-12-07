namespace Bazaar.Architecture.Tests;

/// <summary>
/// Every <c>ComponentManifest</c> declared in src carries a <c>Description</c> (one line, at most 200 characters) and at least one
/// <c>Tags</c> entry, and each tag is lowercase kebab-case. The scan reads the named arguments of each manifest initialiser (regex, not
/// Roslyn). The offenders are src project names, one line each, in <c>manifest-metadata-baseline.txt</c>. The baseline only shrinks: a
/// project with a new incomplete manifest fails, and a listed project that is complete again fails until its line is removed.
/// </summary>
public sealed class ManifestMetadataTests
{
    private const string _baselineFile = "tests/Bazaar.Architecture.Tests/manifest-metadata-baseline.txt";

    private static HashSet<string> Baseline() =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, _baselineFile))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<(string Path, string Text)> ProductionSources() =>
        ArchitectureRules.SourceFiles(
            Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"))
                .Where(d => !Path.GetFileName(d).EndsWith(".Tests", StringComparison.Ordinal)))
        .Where(s => !SingleOwnerSeamTests.IsTestPath(s.Path));

    private static Dictionary<string, List<string>> CurrentProblems() => ComponentManifestScan.MetadataProblemsByProject(ProductionSources());

    /// <summary>A project with a manifest missing Description or Tags, or with a malformed one, is a new violation unless it is in the baseline.</summary>
    [Fact]
    public void No_new_manifest_metadata_offender()
    {
        var baseline = Baseline();
        var added = CurrentProblems()
            .Where(kv => !baseline.Contains(kv.Key))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            added.Length == 0,
            "Every ComponentManifest in src needs Description: and Tags: named arguments in its manifest initialiser. Add a one-line "
            + "Description (at most 200 characters) and at least one lowercase kebab-case tag, e.g. Description: \"Stores vault notes.\", "
            + "Tags: [\"storage\", \"optional\"]. Projects that offend (project: what is missing):\n"
            + string.Join('\n', added.Select(kv => $"{kv.Key}: {string.Join("; ", kv.Value)}")));
    }

    /// <summary>The baseline must only shrink. A listed project that is complete again needs its line removed.</summary>
    [Fact]
    public void Manifest_metadata_baseline_has_no_stale_entries()
    {
        var current = CurrentProblems().Keys.ToHashSet(StringComparer.Ordinal);
        var stale = Baseline().Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            stale.Length == 0,
            "Remove these lines from tests/Bazaar.Architecture.Tests/manifest-metadata-baseline.txt (their manifests now carry Description and Tags), "
            + "and lower the manifest-metadata-baseline count in baseline-counts.txt to match:\n"
            + string.Join('\n', stale));
    }

    /// <summary>Seeded self-check: each rule fires on its own bad manifest, a good manifest passes, and a const or concatenated description counts as present.</summary>
    [Fact]
    public void Seeded_predicate_flags_each_metadata_fault_and_accepts_a_good_manifest()
    {
        const string good = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "good",
                Version: "0.1.0",
                Kind: ComponentKind.Feature,
                DependsOn: [],
                Provides: ["feature:good"],
                Description: "Stores \"quoted\" notes.",
                Tags: ["storage", "optional-extra"]);
            """;
        Assert.Empty(ComponentManifestScan.MetadataProblems(ArgumentsOf(good)));

        const string missingDescription = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Tags: ["storage"]);
            """;
        Assert.Equal(["missing Description"], ComponentManifestScan.MetadataProblems(ArgumentsOf(missingDescription)));

        const string emptyTags = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "Has none.", Tags: []);
            """;
        Assert.Equal(["empty Tags"], ComponentManifestScan.MetadataProblems(ArgumentsOf(emptyTags)));

        const string badTag = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "Bad tag.", Tags: ["Storage_Layer", "ok"]);
            """;
        Assert.Equal(["tag \"Storage_Layer\" is not lowercase kebab-case"], ComponentManifestScan.MetadataProblems(ArgumentsOf(badTag)));

        // The property-initialiser form (public ComponentManifest Manifest { get; } = new(...)) is a manifest too, and must be checked.
        const string propertyForm = """
            public ComponentManifest Manifest { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"]);
            """;
        Assert.Single(ComponentManifestScan.ManifestBodies(propertyForm));
        Assert.Equal(["missing Description", "missing Tags"], ComponentManifestScan.MetadataProblems(ArgumentsOf(propertyForm)));

        var longDescription = new string('x', ComponentManifestScan.MaxDescriptionLength + 1);
        var longManifest = $$"""
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "{{longDescription}}", Tags: ["storage"]);
            """;
        Assert.Equal(
            [$"Description is {ComponentManifestScan.MaxDescriptionLength + 1} characters (max {ComponentManifestScan.MaxDescriptionLength})"],
            ComponentManifestScan.MetadataProblems(ArgumentsOf(longManifest)));

        const string computed = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "Joined " + Noun, Tags: [TagConst, "storage"]);
            """;
        Assert.Empty(ComponentManifestScan.MetadataProblems(ArgumentsOf(computed)));

        const string constant = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: DescriptionText, Tags: ["storage"]);
            """;
        Assert.Empty(ComponentManifestScan.MetadataProblems(ArgumentsOf(constant)));

        const string multiline = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "First\nSecond.", Tags: ["storage"]);
            """;
        Assert.Equal(["Description is not one line"], ComponentManifestScan.MetadataProblems(ArgumentsOf(multiline)));

        const string strayQuote = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "x", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:x"],
                Description: "Ends with a quote\"", Tags: ["storage"]);
            """;
        Assert.Equal(["Description ends with a stray quote or escape"], ComponentManifestScan.MetadataProblems(ArgumentsOf(strayQuote)));
    }

    /// <summary>Seeded self-check: a project with two manifests offends when either one fails, and a test project is not counted.</summary>
    [Fact]
    public void Seeded_project_offends_when_any_of_its_manifests_fails()
    {
        const string complete = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "a", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:a"],
                Description: "Complete.", Tags: ["a"]);
            """;
        const string incomplete = """
            public static ComponentManifest ManifestDefinition { get; } = new(
                Id: "b", Version: "0.1.0", Kind: ComponentKind.Feature, DependsOn: [], Provides: ["feature:b"]);
            """;
        var sources = new (string Path, string Text)[]
        {
            ("src/Bazaar.Seeded.Meta/Complete.cs", complete),
            ("src/Bazaar.Seeded.Meta/Incomplete.cs", incomplete),
            ("src/Bazaar.Seeded.Clean/Complete.cs", complete),
            ("src/Bazaar.Seeded.Clean.Tests/Incomplete.cs", incomplete),
        };

        var problems = ComponentManifestScan.MetadataProblemsByProject(sources);
        Assert.Equal(["Bazaar.Seeded.Meta"], problems.Keys.ToArray());
        Assert.Equal(["missing Description", "missing Tags"], problems["Bazaar.Seeded.Meta"]);
    }

    /// <summary>The argument text of the single manifest in a seeded source.</summary>
    private static string ArgumentsOf(string text) => ComponentManifestScan.ManifestBodies(text).Single();
}
