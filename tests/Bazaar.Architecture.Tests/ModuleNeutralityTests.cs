using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Neutral-plus-provider rule (DECISIONS-LOG round 39, doc 85). Two guards, each with a baseline that only shrinks:
/// 1. Bazaar.Server (core) references no feature or provider project and no vendor package. It may reference
///    Abstractions, Bazaar.Contracts and Cdax.Core projects, plus the kernel names in <see cref="CoreKernelReferences"/>.
/// 2. An Abstractions project references no implementation project and no database or git package.
/// 3. Only a Postgres provider project (name contains "Postgres" or "Npgsql") references Npgsql; a feature project keeps its
///    store behind its own Abstractions interface and puts the Npgsql code in its <c>.Postgres</c> project (doc 04, Database module).
/// </summary>
public class ModuleNeutralityTests
{
    private const string _coreBaselineFile = "tests/Bazaar.Architecture.Tests/core-reference-baseline.txt";
    private const string _npgsqlBaselineFile = "tests/Bazaar.Architecture.Tests/npgsql-feature-baseline.txt";
    private const string _abstractionsBaselineFile = "tests/Bazaar.Architecture.Tests/abstractions-implementation-baseline.txt";

    /// <summary>Projects the core may reference besides Abstractions, Contracts and Cdax.Core.</summary>
    internal static readonly string[] CoreKernelReferences = ["Bazaar.CompanyIdentity", "Bazaar.Host.Options"];

    /// <summary>Packages an Abstractions project must never reference.</summary>
    internal static readonly string[] BannedAbstractionsPackages = ["Npgsql", "LibGit2Sharp"];

    internal static bool IsNeutralReference(string name) =>
        name.EndsWith(".Abstractions", StringComparison.Ordinal)
        || name == "Bazaar.Contracts"
        || name.StartsWith("Cdax.", StringComparison.Ordinal)
        || CoreKernelReferences.Contains(name, StringComparer.Ordinal);

    private static IEnumerable<string> PackageNames(string csproj) =>
        XDocument.Load(csproj).Descendants("PackageReference").Select(e => e.Attribute("Include")?.Value ?? string.Empty).Where(n => n.Length > 0);

    private static IEnumerable<string> SrcProjectFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static HashSet<string> CoreLeaks()
    {
        var csproj = RepoPaths.ProjectFile("Bazaar.Server");
        var projects = ArchitectureRules.ProjectReferenceNames(csproj).Where(n => !IsNeutralReference(n)).Select(n => "project:" + n);
        var packages = PackageNames(csproj).Where(n => !n.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)).Select(n => "package:" + n);
        return projects.Concat(packages).ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> AbstractionsLeaks()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SrcProjectFiles())
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!name.EndsWith(".Abstractions", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var reference in ArchitectureRules.ProjectReferenceNames(file).Where(n => !IsNeutralReference(n)))
            {
                found.Add($"{name} -> project:{reference}");
            }

            foreach (var package in PackageNames(file).Where(p => BannedAbstractionsPackages.Contains(p, StringComparer.Ordinal)))
            {
                found.Add($"{name} -> package:{package}");
            }
        }

        return found;
    }

    /// <summary>
    /// Projects that are Postgres by nature although the name does not say so: the host composition roots, the database test kit,
    /// the migration adapter, and providers named after the product (Pg Full Text Search, pg_basebackup). Bazaar.Admin is one of the named
    /// hosts (DECISIONS-LOG 2026-11-29, with Bazaar.Server, Host and Setup.Host): its apply gate is a composition root that registers the
    /// stores of the features the admin commands compose. The exemption covers that composition root only; Admin's feature code stays neutral.
    /// </summary>
    internal static readonly string[] PostgresByNature =
    [
        "Bazaar.Server.Host", "Bazaar.Client.Tui.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin", "Bazaar.Testing", "Bazaar.Server.Data.Migrations",
        "Bazaar.Search.PgFts", "Bazaar.Server.Components.Backup.PgBasebackup",
    ];

    internal static bool IsPostgresProvider(string name) =>
        name.Contains("Postgres", StringComparison.Ordinal) || name.Contains("Npgsql", StringComparison.Ordinal)
        || PostgresByNature.Contains(name, StringComparer.Ordinal);

    private static HashSet<string> NpgsqlFeatureLeaks() =>
        SrcProjectFiles()
            .Where(f => !IsPostgresProvider(Path.GetFileNameWithoutExtension(f)) && PackageNames(f).Contains("Npgsql", StringComparer.Ordinal))
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> Baseline(string file) =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, file))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static void AssertNoNew(HashSet<string> current, string baselineFile, string what)
    {
        var added = current.Where(p => !Baseline(baselineFile).Contains(p)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(added.Length == 0, what + "\n" + string.Join('\n', added));
    }

    private static void AssertNoStale(HashSet<string> current, string baselineFile)
    {
        var stale = Baseline(baselineFile).Where(p => !current.Contains(p)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, $"Remove these lines from {baselineFile} (leak fixed or project gone):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Core_references_no_new_feature_or_provider()
    {
        AssertNoNew(
            CoreLeaks(),
            _coreBaselineFile,
            "Bazaar.Server (core) must not reference feature or provider projects or vendor packages; the host composes them (DECISIONS-LOG round 39).");
    }

    /// <summary>The core holds no source file (BAZAAR-COMPONENTS section 3.5, PROPOSED): it is an umbrella of references only.</summary>
    internal static IEnumerable<string> CoreSourceFiles(string coreDirectory) =>
        Directory.EnumerateFiles(coreDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Select(f => Path.GetRelativePath(coreDirectory, f));

    [Fact]
    public void Core_holds_no_source_file() =>
        Assert.Empty(CoreSourceFiles(RepoPaths.SourceDirectory("Bazaar.Server")));

    [Fact]
    public void Core_source_scan_flags_a_planted_file()
    {
        var directory = Path.Combine(Path.GetTempPath(), "core-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "Hosting"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "Hosting", "Feature.cs"), "class Feature {}");
            Directory.CreateDirectory(Path.Combine(directory, "obj"));
            File.WriteAllText(Path.Combine(directory, "obj", "Generated.cs"), "class Generated {}");
            Assert.Equal([Path.Combine("Hosting", "Feature.cs")], CoreSourceFiles(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Core_reference_baseline_has_no_stale_entries() => AssertNoStale(CoreLeaks(), _coreBaselineFile);

    [Fact]
    public void Abstractions_reference_no_new_implementation()
    {
        AssertNoNew(
            AbstractionsLeaks(),
            _abstractionsBaselineFile,
            "An Abstractions project must not reference an implementation project or a database or git package (DECISIONS-LOG round 39).");
    }

    [Fact]
    public void Abstractions_baseline_has_no_stale_entries() => AssertNoStale(AbstractionsLeaks(), _abstractionsBaselineFile);

    [Fact]
    public void No_new_feature_project_references_Npgsql()
    {
        AssertNoNew(
            NpgsqlFeatureLeaks(),
            _npgsqlBaselineFile,
            "Only a *.Postgres provider project may reference Npgsql; put the store behind an Abstractions interface and implement it in the feature's .Postgres project (doc 04, Database module).");
    }

    [Fact]
    public void Npgsql_feature_baseline_has_no_stale_entries() => AssertNoStale(NpgsqlFeatureLeaks(), _npgsqlBaselineFile);

    [Fact]
    public void Postgres_provider_names_are_recognised()
    {
        Assert.True(IsPostgresProvider("Bazaar.Server.Kodo.Postgres"));
        Assert.True(IsPostgresProvider("Bazaar.Server.ReadAudit.Npgsql"));
        Assert.False(IsPostgresProvider("Bazaar.Server.Vault"));
    }

    [Fact]
    public void Neutral_rule_flags_a_seeded_implementation_reference()
    {
        Assert.True(IsNeutralReference("Bazaar.Server.Git.Abstractions"));
        Assert.True(IsNeutralReference("Cdax.Core.Hosting"));
        Assert.False(IsNeutralReference("Bazaar.Server.Vault"));
        Assert.False(IsNeutralReference("Bazaar.Server.Providers.Linux"));
    }
}
