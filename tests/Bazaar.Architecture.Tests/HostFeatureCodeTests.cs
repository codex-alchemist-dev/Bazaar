using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Shrink-only guards that keep feature code and SQL out of the host (owner direction 2026-11-30; CLAUDE.md "Bazaar.Server and
/// Bazaar.Server.Host hold composition only"; docs/design/04 rule 1; audit finding A-2). Two baselines:
/// <c>host-npgsql-baseline.txt</c> lists host source files (and the host project file) that still name Npgsql, and
/// <c>host-feature-files-baseline.txt</c> lists host source files that are not composition. Both only shrink: a new offender is a
/// failure and a cleared file must leave its list. The feature code moves to its own module (<c>&lt;Feature&gt;</c>,
/// <c>&lt;Feature&gt;.Abstractions</c>, <c>&lt;Feature&gt;.Postgres</c>).
/// </summary>
public sealed class HostFeatureCodeTests
{
    private const string _npgsqlBaseline = "tests/Bazaar.Architecture.Tests/host-npgsql-baseline.txt";
    private const string _featureBaseline = "tests/Bazaar.Architecture.Tests/host-feature-files-baseline.txt";

    /// <summary>Composition and startup files that declare their own types on purpose; each line is <c>path | reason</c>.</summary>
    private const string _debtBaseline = "tests/Bazaar.Architecture.Tests/host-composition-debt-baseline.txt";

    private const string _allowedComposition = "tests/Bazaar.Architecture.Tests/host-composition-allowed.txt";

    /// <summary>The host that doc 04 rule 1 names. The other named hosts are not in scope of this rule.</summary>
    private const string _host = "Bazaar.Server.Host";

    /// <summary>Host folders and files that are composition: wiring, start-up, the entry point.</summary>
    private static readonly string[] _compositionPrefixes =
    [
        "src/Bazaar.Server.Host/Composition/",
        "src/Bazaar.Server.Host/Startup/",
        "src/Bazaar.Server.Host/Program.cs",
        "src/Bazaar.Server.Host/Usings.cs",
    ];

    private static readonly Regex _npgsql = new(@"\bNpgsql", RegexOptions.CultureInvariant);
    private static readonly Regex _npgsqlPackage = new(@"<PackageReference\s+Include=""Npgsql[""\.]", RegexOptions.CultureInvariant);

    /// <summary>Repo-relative paths of host sources that name Npgsql.</summary>
    internal static IEnumerable<string> NpgsqlOffenders(IEnumerable<(string Path, string Text)> sources) =>
        sources
            .Where(s => _npgsql.IsMatch(s.Text))
            .Select(s => s.Path.Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    /// <summary>A top-level type declaration other than a static class (extension classes are wiring; every other type holds logic or state).</summary>
    private static readonly Regex _typeDeclaration = new(
        @"^(?:public |internal )?(?:sealed |abstract |partial |readonly |ref )*(?:class|record(?: struct| class)?|struct|interface|enum) ",
        RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>SQL text or an <c>HttpClient</c> in a string or a type name: feature work, not wiring.</summary>
    private static readonly Regex _featureContent = new(
        @"""[^""\n]*\b(?:SELECT|INSERT INTO|DELETE FROM|UPDATE\s+[a-z_.]+\s+SET)\b|\bHttpClient\b",
        RegexOptions.CultureInvariant);

    private static bool InCompositionFolder(string path) =>
        _compositionPrefixes.Any(c => path.StartsWith(c, StringComparison.Ordinal));

    /// <summary>
    /// Repo-relative paths of host source files that are not composition. A file outside <c>Composition/</c> and <c>Startup/</c> always
    /// counts. A file inside them counts too when it declares a non-static top-level type, or holds SQL or <c>HttpClient</c>, unless
    /// <paramref name="allowed"/> names it with a written reason (BAZAAR-COMPONENTS section 6 rule 9): a folder name alone proves nothing.
    /// </summary>
    internal static IEnumerable<string> FeatureFiles(IEnumerable<(string Path, string Text)> sources, ISet<string> allowed) =>
        sources
            .Select(s => (Path: s.Path.Replace('\\', '/'), s.Text))
            .Where(s => !InCompositionFolder(s.Path)
                || (!allowed.Contains(s.Path)
                    && (HasNonStaticType(s.Text) || _featureContent.IsMatch(s.Text))))
            .Select(s => s.Path)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    private static bool HasNonStaticType(string text) =>
        _typeDeclaration.Count(text) > 0;

    private static IEnumerable<(string Path, string Text)> HostSources() =>
        ArchitectureRules.SourceFiles([Path.Combine(RepoPaths.Root, "src", _host)]);

    private static IEnumerable<string> NpgsqlCurrent()
    {
        var found = NpgsqlOffenders(HostSources()).ToList();
        var project = RepoPaths.ProjectFile(_host);
        if (_npgsqlPackage.IsMatch(File.ReadAllText(project)))
        {
            found.Add(Path.GetRelativePath(RepoPaths.Root, project).Replace('\\', '/'));
        }

        return found.Order(StringComparer.Ordinal);
    }

    private static IEnumerable<string> FeatureCurrent() => FeatureFiles(HostSources(), Baseline(_allowedComposition));

    private static HashSet<string> Baseline(string file) =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, file))
            .Select(l => l.Split('|')[0].Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void No_new_npgsql_in_host() =>
        Assert.Empty(NpgsqlCurrent().Where(o => !Baseline(_npgsqlBaseline).Contains(o)).ToArray());

    [Fact]
    public void Host_npgsql_baseline_has_no_stale_entries()
    {
        var current = NpgsqlCurrent().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline(_npgsqlBaseline).Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from host-npgsql-baseline.txt (no longer name Npgsql):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void No_new_feature_files_in_host() =>
        Assert.Empty(FeatureCurrent().Where(o => !Baseline(_featureBaseline).Contains(o) && !Baseline(_debtBaseline).Contains(o)).ToArray());

    [Fact]
    public void Host_feature_files_baseline_has_no_stale_entries()
    {
        var current = FeatureCurrent().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline(_featureBaseline).Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from host-feature-files-baseline.txt (moved or deleted):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Host_composition_debt_baseline_has_no_stale_entries()
    {
        var current = FeatureCurrent().ToHashSet(StringComparer.Ordinal);
        var stale = Baseline(_debtBaseline).Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, "Remove these lines from host-composition-debt-baseline.txt (moved or deleted):\n" + string.Join('\n', stale));
    }

    [Fact]
    public void Npgsql_predicate_flags_sql_stores_only()
    {
        Assert.Equal(["src/Bazaar.Server.Host/Lucky/A.cs"], NpgsqlOffenders([
            ("src/Bazaar.Server.Host/Lucky/A.cs", "using Npgsql;"),
            ("src/Bazaar.Server.Host/Lucky/B.cs", "var x = 1;"),
        ]).ToArray());
    }

    [Fact]
    public void Feature_predicate_skips_wiring_and_catches_feature_types_hiding_in_composition()
    {
        var none = new HashSet<string>(StringComparer.Ordinal);
        var found = FeatureFiles(
        [
            ("src/Bazaar.Server.Host/Composition/Wiring.cs", "public static class Wiring { }"),
            ("src/Bazaar.Server.Host/Startup/Y.cs", "public static class Y { }"),
            ("src/Bazaar.Server.Host/Program.cs", "var x = 1;"),
            ("src/Bazaar.Server.Host/Composition/Hidden.cs", "namespace N;\n\npublic sealed class HiddenFeature { }"),
            ("src/Bazaar.Server.Host/Startup/Sql.cs", "public static class Sql { const string S = \"SELECT 1\"; }"),
            ("src/Bazaar.Server.Host/Status/B.cs", "public static class B { }"),
        ], none).ToArray();
        Assert.Equal(["src/Bazaar.Server.Host/Composition/Hidden.cs", "src/Bazaar.Server.Host/Startup/Sql.cs", "src/Bazaar.Server.Host/Status/B.cs"], found);
    }

    [Fact]
    public void Allowed_composition_files_exist_and_each_carries_a_reason()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoPaths.Root, _allowedComposition))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();
        Assert.All(lines, l => Assert.True(l.Contains('|') && l.Split('|')[1].Trim().Length > 10, "No reason: " + l));
        Assert.All(lines, l => Assert.True(File.Exists(Path.Combine(RepoPaths.Root, l.Split('|')[0].Trim())), "Stale entry: " + l));
    }

    [Fact]
    public void Feature_predicate_lets_an_allowed_composition_file_stand()
    {
        var allowed = new HashSet<string>(["src/Bazaar.Server.Host/Composition/Adapter.cs"], StringComparer.Ordinal);
        Assert.Empty(FeatureFiles([("src/Bazaar.Server.Host/Composition/Adapter.cs", "public sealed class Adapter { }")], allowed));
    }

    /// <summary>The only route maps <c>Program.cs</c> may call: platform routes. Each name is listed on purpose; adding one needs a docs change (BAZAAR-COMPONENTS section 3.2).</summary>
    private static readonly string[] _platformMaps =
    [
        "MapBazaarStatus", "MapBazaarWebAdmin", "MapBazaarUpdateFeed", "MapBazaarSignIn", "MapBazaarSignInWebAuthn",
        "MapBazaarAuthWhoAmI", "MapBazaarAuthSignOut", "MapBazaarSettingsRoutes", "MapBazaarSetup", "MapBazaarWireTransports",
        "MapBazaarWireDiscovery", "MapBazaarModuleEndpoints",
    ];

    private static readonly Regex _mapCall = new(@"\bMap[A-Za-z]*\(", RegexOptions.CultureInvariant);

    /// <summary>Map calls in a program source that are not on the platform list.</summary>
    internal static IEnumerable<string> ModuleRouteMaps(string programText) =>
        _mapCall.Matches(programText)
            .Select(m => m.Value.TrimEnd('('))
            .Where(name => !_platformMaps.Contains(name, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

    [Fact]
    public void Program_maps_platform_routes_only() =>
        Assert.Empty(ModuleRouteMaps(File.ReadAllText(Path.Combine(RepoPaths.Root, "src", _host, "Program.cs"))).ToArray());

    [Fact]
    public void Program_guard_flags_a_planted_module_route_map() =>
        Assert.Equal(["MapBazaarVaultRoutes"], ModuleRouteMaps("app.MapBazaarStatus();\napp.MapBazaarVaultRoutes(g);").ToArray());
}
