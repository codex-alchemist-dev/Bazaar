using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Baseline-zero section F guards (docs/design/40, CLAUDE.md "Design docs are law"). Three shrink-only ratchets, each with a
/// seeded self-check of its predicate:
/// <list type="number">
/// <item>Windows-only API stays in Windows-named provider projects (<c>windows-api-scope-baseline.txt</c>).</item>
/// <item>Every feature project the host composes has a <c>&lt;Name&gt;.Abstractions</c> project (<c>feature-abstractions-baseline.txt</c>).</item>
/// <item>Every feature project the host composes declares its manifest: a <c>*Manifest</c> type, or the <c>ComponentManifest</c> definition the component class exposes (<c>module-manifest-baseline.txt</c>).</item>
/// </list>
/// Baselines only shrink: a new offender fails, and a listed entry that no longer offends fails until its line is removed.
/// </summary>
public class SectionFGuardTests
{
    private const string _windowsBaseline = "tests/Bazaar.Architecture.Tests/windows-api-scope-baseline.txt";
    private const string _abstractionsBaseline = "tests/Bazaar.Architecture.Tests/feature-abstractions-baseline.txt";
    private const string _manifestBaseline = "tests/Bazaar.Architecture.Tests/module-manifest-baseline.txt";

    /// <summary>Project-name segments that mark a platform provider project, where Windows-only API code belongs.</summary>
    internal static readonly string[] WindowsProviderSegments = [".Windows", ".Dpapi", ".WebView2"];

    private static readonly Regex _manifestType = new(@"\b(class|record|struct|interface)\s+\w*Manifest\b|\bManifestDefinition\b|\bComponentManifest\b", RegexOptions.CultureInvariant);

    /// <summary>True when a project directory name is a Windows-only provider (allowed to use Windows-only API).</summary>
    internal static bool IsWindowsProvider(string project) =>
        project.EndsWith("Windows", StringComparison.Ordinal)
        || WindowsProviderSegments.Any(s => project.Contains(s, StringComparison.Ordinal));

    /// <summary>Source-project folder name for a repo-relative path under src/, or null.</summary>
    internal static string? ProjectOf(string repoRelativePath)
    {
        var parts = repoRelativePath.Replace('\\', '/').Split('/');
        return parts.Length > 2 && parts[0] == "src" ? parts[1] : null;
    }

    /// <summary>Repo-relative paths of Windows-only API use outside Windows-named provider projects.</summary>
    internal static IEnumerable<string> WindowsScopeOffenders(IEnumerable<(string Path, string Text)> sources) =>
        ArchitectureRules.WindowsOnlySourceFindings(sources)
            .Select(f => f[..f.IndexOf(':')].Replace('\\', '/'))
            .Distinct(StringComparer.Ordinal)
            .Where(p => ProjectOf(p) is { } project && !IsWindowsProvider(project))
            .Order(StringComparer.Ordinal);

    /// <summary>
    /// Provider project name suffixes (last dot segment). A provider implements a neutral module's Abstractions; it does not own
    /// one, so it is exempt from the Abstractions rule. Providers still declare a manifest (decision 2026-11-29).
    /// </summary>
    internal static readonly string[] ProviderSuffixes =
    [
        "Postgres", "Npgsql", "Windows", "Linux", "Dpapi", "Tpm", "Keyring", "OpenBao", "Fido2", "Roslyn", "HyperV", "Kvm",
        "Vsock", "HyperVSocket", "Nftables", "Wasmtime", "Gemini", "OpenAi", "Anthropic", "FreeLlmApi", "ClaudeCode", "ClaudeLane",
        "Restic", "PgBasebackup", "DirectoryTarget", "Remote", "Gateway", "FileSystem", "LibGit2", "GitHub", "GitLab", "Git",
        "Cloudflare", "Generic", "ScamBait", "MimeKit", "Fcm", "UnifiedPush", "WebView2", "Garnet", "Valkey", "WindowsSandbox",
        "Fake", "Vault",
    ];

    /// <summary>
    /// Named hosts and the core kernel. They compose modules rather than being composed, so the feature rules do not apply
    /// (core is a named host, decision 2026-11-29).
    /// </summary>
    internal static readonly string[] NamedHostProjects =
        ["Bazaar.Server", "Bazaar.Server.Host", "Bazaar.Server.Setup.Host", "Bazaar.Admin"];

    /// <summary>True for a provider project: its last dot segment is a provider suffix, or it is a &lt;Neutral&gt;.Module.&lt;Provider&gt; project.</summary>
    internal static bool IsProviderProject(string project) =>
        project.Contains(".Module.", StringComparison.Ordinal)
        || ProviderSuffixes.Contains(project.Split('.')[^1], StringComparer.Ordinal);

    /// <summary>Project names the host references that live in src (names only).</summary>
    internal static IEnumerable<string> HostComposedProjects(IEnumerable<string> hostReferenceNames, IEnumerable<string> srcProjectNames)
    {
        var src = srcProjectNames.ToHashSet(StringComparer.Ordinal);
        return hostReferenceNames
            .Where(n => src.Contains(n) && !n.EndsWith(".Abstractions", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
    }

    /// <summary>
    /// The doc-named home of a server feature's Abstractions (doc 56 names Bazaar.OfflineSync.Abstractions for Bazaar.Server.OfflineSync).
    /// Only Bazaar.Server.&lt;X&gt; maps to Bazaar.&lt;X&gt;.Abstractions; any other name has no alias.
    /// </summary>
    internal static string DocNamedAbstractions(string project) =>
        project.StartsWith("Bazaar.Server.", StringComparison.Ordinal)
            ? "Bazaar." + project["Bazaar.Server.".Length..] + ".Abstractions"
            : project + ".Abstractions";

    /// <summary>
    /// True for a part project (<c>&lt;Feature&gt;.&lt;Part&gt;</c>) that references <c>&lt;Feature&gt;.Abstractions</c>: it is part of that feature and
    /// shares its Abstractions (doc 40, "Feature parts", PROPOSED 2026-11-29).
    /// </summary>
    internal static bool SharesFeatureAbstractions(string project, ISet<string> src, Func<string, IEnumerable<string>> referencesOf)
    {
        var parts = project.Split('.');
        var refs = referencesOf(project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = parts.Length - 1; n >= 2; n--)
        {
            var prefix = string.Join('.', parts[..n]);
            // Each prefix's own name, and its doc-named alias (Bazaar.Server.Gc -> Bazaar.Gc), compared ignoring case so GC and Gc match.
            foreach (var abstractions in new[] { prefix + ".Abstractions", DocNamedAbstractions(prefix) })
            {
                if (abstractions.Equals(project, StringComparison.OrdinalIgnoreCase)) continue;
                if (src.Contains(abstractions) && refs.Contains(abstractions)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Composed feature projects that have no <c>&lt;Name&gt;.Abstractions</c> project among the src project names. A part project that references
    /// its feature's Abstractions is covered by it (<see cref="SharesFeatureAbstractions"/>) when <paramref name="referencesOf"/> is given.
    /// </summary>
    internal static IEnumerable<string> MissingAbstractions(IEnumerable<string> composed, IEnumerable<string> srcProjectNames, Func<string, IEnumerable<string>>? referencesOf = null)
    {
        var src = srcProjectNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return composed
            .Where(p => !NamedHostProjects.Contains(p, StringComparer.Ordinal) && !IsProviderProject(p))
            .Where(p => !src.Contains(p + ".Abstractions") && !src.Contains(DocNamedAbstractions(p)))
            .Where(p => referencesOf is null || !SharesFeatureAbstractions(p, src, referencesOf))
            .Order(StringComparer.Ordinal);
    }

    /// <summary>Composed projects whose source declares no type named *Manifest. <paramref name="projectSources"/> maps name to its source text.</summary>
    internal static IEnumerable<string> MissingManifest(IEnumerable<string> composed, IReadOnlyDictionary<string, string> projectSources) =>
        composed
            .Where(p => !NamedHostProjects.Contains(p, StringComparer.Ordinal))
            .Where(p => !projectSources.TryGetValue(p, out var text) || !_manifestType.IsMatch(text))
            .Order(StringComparer.Ordinal);

    private static HashSet<string> Baseline(string file) =>
        File.ReadAllLines(Path.Combine(RepoPaths.Root, file))
            .Select(l => l.Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> SrcProjectDirectories() =>
        Directory.EnumerateDirectories(Path.Combine(RepoPaths.Root, "src"));

    private static IEnumerable<string> SrcProjectNames() =>
        SrcProjectDirectories().Select(Path.GetFileName).Where(n => n is not null).Select(n => n!);

    private static IEnumerable<string> ComposedNames() =>
        MissingCandidates(ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile("Bazaar.Server.Host")));

    private static IEnumerable<string> MissingCandidates(IEnumerable<string> hostRefs) =>
        HostComposedProjects(hostRefs, SrcProjectNames());

    private static void AssertNoNew(IEnumerable<string> offenders, string baselineFile, string rule)
    {
        var baseline = Baseline(baselineFile);
        var added = offenders.Where(o => !baseline.Contains(o)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(added.Length == 0, rule + "\nNew offenders:\n" + string.Join('\n', added));
    }

    private static void AssertNoStale(IEnumerable<string> offenders, string baselineFile)
    {
        var current = offenders.ToHashSet(StringComparer.Ordinal);
        var stale = Baseline(baselineFile).Where(b => !current.Contains(b)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0, $"Remove these lines from {baselineFile} (no longer offend):\n" + string.Join('\n', stale));
    }

    private static IEnumerable<string> WindowsOffenders() =>
        WindowsScopeOffenders(ArchitectureRules.SourceFiles(SrcProjectDirectories()));

    private static IEnumerable<string> AbstractionsOffenders() =>
        MissingAbstractions(ComposedNames(), SrcProjectNames(), name => ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(name)));

    private static IEnumerable<string> ManifestOffenders()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ComposedNames())
        {
            var dir = Path.Combine(RepoPaths.Root, "src", name);
            if (!Directory.Exists(dir)) continue;
            sources[name] = string.Join('\n', ArchitectureRules.SourceFiles([dir]).Select(s => s.Text));
        }
        return MissingManifest(ComposedNames(), sources);
    }

    [Fact]
    public void No_new_windows_only_api_outside_windows_providers() =>
        AssertNoNew(WindowsOffenders(), _windowsBaseline, "Windows-only API belongs in a Windows-named provider project (*.Windows).");

    [Fact]
    public void Windows_scope_baseline_has_no_stale_entries() => AssertNoStale(WindowsOffenders(), _windowsBaseline);

    [Fact]
    public void No_new_composed_feature_without_abstractions() =>
        AssertNoNew(AbstractionsOffenders(), _abstractionsBaseline, "A feature the host composes needs a <Name>.Abstractions project (docs/design/40).");

    [Fact]
    public void Abstractions_baseline_has_no_stale_entries() => AssertNoStale(AbstractionsOffenders(), _abstractionsBaseline);

    [Fact]
    public void No_new_composed_feature_without_manifest() =>
        AssertNoNew(ManifestOffenders(), _manifestBaseline, "A feature the host composes declares a *Manifest type (module manifest rule).");

    [Fact]
    public void Manifest_baseline_has_no_stale_entries() => AssertNoStale(ManifestOffenders(), _manifestBaseline);

    /// <summary>Seeded self-check for all three predicates with planted inputs.</summary>
    [Fact]
    public void Seeded_predicates_flag_violations_and_not_clean_inputs()
    {
        Assert.Equal(["src/Bazaar.Server.Seeded/Leak.cs"], WindowsScopeOffenders([
            ("src/Bazaar.Server.Seeded/Leak.cs", "using Microsoft.Win32;"),
            ("src/Bazaar.Server.Seeded/Handles.cs", "using Microsoft.Win32.SafeHandles;"),
            ("src/Bazaar.Server.Seeded.Windows/Ok.cs", "using Microsoft.Win32;"),
            ("src/Bazaar.Server.Seeded/Clean.cs", "class C {}"),
        ]).ToArray());

        Assert.True(IsWindowsProvider("Bazaar.Client.Windows") && IsWindowsProvider("Bazaar.Secrets.Windows") && !IsWindowsProvider("Bazaar.Garnet"));

        var names = new[] { "Bazaar.Seeded", "Bazaar.Seeded.Abstractions", "Bazaar.Lonely", "Bazaar.OfflineSync.Abstractions" };
        Assert.Equal(["Bazaar.Server.Lonely"], MissingAbstractions(["Bazaar.Server.Lonely"], names));
        Assert.Empty(MissingAbstractions(["Bazaar.Server.OfflineSync"], names));
        Assert.Equal(["Bazaar.Lonely"], MissingAbstractions(["Bazaar.Seeded", "Bazaar.Lonely", "Bazaar.Server", "Bazaar.Store.Postgres", "Bazaar.Store.Module.Fido2"], names).ToArray());
        var partRefs = new Dictionary<string, string[]>
        {
            ["Bazaar.Seeded.Part"] = ["Bazaar.Seeded.Abstractions"],
            ["Bazaar.Seeded.Loose"] = [],
        };
        var partNames = new[] { "Bazaar.Seeded", "Bazaar.Seeded.Abstractions", "Bazaar.Seeded.Part", "Bazaar.Seeded.Loose" };
        Assert.Equal(["Bazaar.Seeded.Loose"], MissingAbstractions(["Bazaar.Seeded.Part", "Bazaar.Seeded.Loose"], partNames, n => partRefs[n]).ToArray());
        // Case-insensitive alias: Bazaar.Server.Gc is covered by Bazaar.GC.Abstractions (doc name Bazaar.Gc.Abstractions), and its part Gc.Archive shares it.
        var gcNames = new[] { "Bazaar.Server.Gc", "Bazaar.GC.Abstractions", "Bazaar.Server.Gc.Archive" };
        var gcRefs = new Dictionary<string, string[]> { ["Bazaar.Server.Gc.Archive"] = ["Bazaar.GC.Abstractions"], ["Bazaar.Server.Gc.Skimmer"] = [] };
        Assert.Empty(MissingAbstractions(["Bazaar.Server.Gc", "Bazaar.Server.Gc.Archive"], gcNames, n => gcRefs.GetValueOrDefault(n, [])));
        Assert.Equal(["Bazaar.Server.Gc.Skimmer"], MissingAbstractions(["Bazaar.Server.Gc.Skimmer"], gcNames, n => gcRefs[n]).ToArray());
        Assert.True(IsProviderProject("Bazaar.Store.Postgres") && IsProviderProject("Bazaar.Store.Module.Fido2") && !IsProviderProject("Bazaar.Store"));

        var sources = new Dictionary<string, string>
        {
            ["Bazaar.Seeded"] = "public sealed record SeededManifest(string Name);",
            ["Bazaar.Lonely"] = "public sealed class Plain {}",
        };
        sources["Bazaar.Component"] = "public sealed class CComponent { public static ComponentManifest ManifestDefinition { get; } = new(); }";
        Assert.Equal(["Bazaar.Lonely", "Bazaar.Missing"], MissingManifest(["Bazaar.Seeded", "Bazaar.Lonely", "Bazaar.Missing", "Bazaar.Component"], sources).ToArray());
    }
}
