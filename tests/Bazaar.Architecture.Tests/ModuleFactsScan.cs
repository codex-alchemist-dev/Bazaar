using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Reads module facts out of src source text, by regex (a ratchet, not a parser): which component manifests a project declares with which
/// dependencies, which project declares each type, and which services a project looks up through <c>GetRequiredService</c> and the like.
/// The facts belong in the manifest, so these scans compare what the code does with what the manifest says.
/// </summary>
internal static partial class ModuleFactsScan
{
    /// <summary>A type declaration: <c>public</c> or <c>internal</c> interface, class, record or struct.</summary>
    [GeneratedRegex(@"\b(?:public|internal)\s+(?:(?:sealed|static|abstract|partial|readonly|unsafe)\s+)*(?:interface|class|record\s+struct|record|struct)\s+(\w+)", RegexOptions.CultureInvariant)]
    private static partial Regex TypeDeclaration();

    /// <summary>A service lookup on a service provider: <c>GetRequiredService&lt;T&gt;</c> and its siblings. The type is the first generic argument.</summary>
    [GeneratedRegex(@"\b(?:GetRequiredService|GetService|GetServices|GetKeyedService|GetRequiredKeyedService)\s*<\s*([\w.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceLookup();

    /// <summary>The <c>Id:</c> named argument of a manifest, or its first positional string literal.</summary>
    [GeneratedRegex(@"\bId\s*:\s*""([^""]+)""|^\s*""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex ManifestId();

    /// <summary>The bracketed list of a named argument, for example <c>DependsOn: [..]</c>.</summary>
    private static Regex ListArgument(string name) =>
        new(@"\b" + name + @"\s*:\s*\[([^\]]*)\]", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"""([^""\r\n]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex StringLiteral();

    /// <summary>One manifest read from source.</summary>
    /// <param name="Project">The src project that declares it.</param>
    /// <param name="Id">The component id, or null when the manifest does not name one by literal.</param>
    /// <param name="Declared">The hard and soft dependency ids it declares.</param>
    internal sealed record ManifestFacts(string Project, string? Id, IReadOnlyList<string> Declared);

    /// <summary>The manifests declared in src source.</summary>
    internal static IEnumerable<ManifestFacts> Manifests(IEnumerable<(string Path, string Text)> sources)
    {
        var hard = ListArgument("DependsOn");
        var soft = ListArgument("SoftDependsOn");
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            foreach (var body in ComponentManifestScan.ManifestBodies(text))
            {
                var idMatch = ManifestId().Match(body);
                var id = idMatch.Success ? (idMatch.Groups[1].Success ? idMatch.Groups[1].Value : idMatch.Groups[2].Value) : null;
                var declared = new[] { hard, soft }
                    .SelectMany(r => r.Matches(body).SelectMany(m => StringLiteral().Matches(m.Groups[1].Value)))
                    .Select(m => m.Groups[1].Value)
                    .ToArray();
                yield return new ManifestFacts(project, id, declared);
            }
        }
    }

    /// <summary>The src projects that declare each type name (a name declared in several projects maps to all of them).</summary>
    internal static Dictionary<string, HashSet<string>> TypeOwners(IEnumerable<(string Path, string Text)> sources)
    {
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            foreach (Match m in TypeDeclaration().Matches(text))
            {
                if (!owners.TryGetValue(m.Groups[1].Value, out var set))
                {
                    owners[m.Groups[1].Value] = set = new HashSet<string>(StringComparer.Ordinal);
                }

                set.Add(project);
            }
        }

        return owners;
    }

    /// <summary>The (project, type name) pairs a project looks up through a service provider, the type's namespace dropped.</summary>
    internal static IEnumerable<(string Project, string Type)> ServiceLookups(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            foreach (Match m in ServiceLookup().Matches(text))
            {
                yield return (project, m.Groups[1].Value.Split('.')[^1]);
            }
        }
    }

    /// <summary>
    /// Component ids that own a project's types: the manifests of the project, and of its base project when it is an <c>.Abstractions</c>
    /// project (the base project is the feature that implements the contract).
    /// </summary>
    internal static IReadOnlyList<string> OwnerIds(string declaringProject, ILookup<string, ManifestFacts> byProject)
    {
        var candidates = declaringProject.EndsWith(".Abstractions", StringComparison.Ordinal)
            ? [declaringProject, declaringProject[..^".Abstractions".Length]]
            : new[] { declaringProject };
        return candidates.SelectMany(c => byProject[c]).Select(m => m.Id).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Cross-module service lookups whose owning component is not among the project's manifests' declared dependencies (hard or soft). A
    /// lookup counts only when the type is declared in exactly one project, that project is not the looking-up one, and the declaring
    /// project (or its base project) has a manifest. When several components own the type, naming any of them satisfies the rule.
    /// Each result reads <c>Project (ids): needs one of [owners] for Type</c>.
    /// </summary>
    internal static IEnumerable<string> UndeclaredDependencies(IEnumerable<(string Path, string Text)> sources)
    {
        var list = sources.ToList();
        var manifests = Manifests(list).ToList();
        var byProject = manifests.ToLookup(m => m.Project, StringComparer.Ordinal);
        var owners = TypeOwners(list);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (project, type) in ServiceLookups(list).Distinct())
        {
            var own = byProject[project].ToList();
            if (own.Count == 0 || !owners.TryGetValue(type, out var declaring) || declaring.Count != 1)
            {
                continue;
            }

            var declaringProject = declaring.First();
            if (declaringProject == project)
            {
                continue;
            }

            var ownerIds = OwnerIds(declaringProject, byProject);
            var ownIds = own.Select(m => m.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var declared = own.SelectMany(m => m.Declared).ToHashSet(StringComparer.Ordinal);
            if (ownerIds.Count == 0 || ownerIds.Any(id => ownIds.Contains(id) || declared.Contains(id)))
            {
                continue;
            }

            var line = $"{project} ({string.Join(", ", ownIds.Order(StringComparer.Ordinal))}): needs one of [{string.Join(", ", ownerIds.Order(StringComparer.Ordinal))}] for {type}";
            if (seen.Add(line))
            {
                yield return line;
            }
        }
    }

    /// <summary>
    /// The component classes in src source: classes that list <c>ICdaxModule</c> among their bases, as <c>Namespace.Name</c> with their project.
    /// </summary>
    internal static IEnumerable<(string Type, string Project)> ComponentTypes(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            var ns = Regex.Match(text, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (!ns.Success)
            {
                continue;
            }

            foreach (Match m in Regex.Matches(text, @"\b(?:public|internal)\s+(?:(?:sealed|static|abstract|partial)\s+)*class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*[^{;]*\bICdaxModule\b", RegexOptions.CultureInvariant))
            {
                yield return ($"{ns.Groups[1].Value}.{m.Groups[1].Value}", project);
            }
        }
    }

    /// <summary>The pane module classes in src source: classes that list <c>IPaneModule</c> among their bases, as <c>Namespace.Name</c> with their project.</summary>
    internal static IEnumerable<(string Type, string Project)> PaneModuleTypes(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            var ns = Regex.Match(text, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (!ns.Success)
            {
                continue;
            }

            foreach (Match m in Regex.Matches(text, @"\b(?:public|internal)\s+(?:(?:sealed|static|abstract|partial)\s+)*class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*[^{;]*\bIPaneModule\b", RegexOptions.CultureInvariant))
            {
                yield return ($"{ns.Groups[1].Value}.{m.Groups[1].Value}", project);
            }
        }
    }

    /// <summary>Every public or internal class in src source with its namespace, project and the text of the file that declares it.</summary>
    internal static IEnumerable<(string Type, string Project, string Text)> ClassFiles(IEnumerable<(string Path, string Text)> sources)
    {
        foreach (var (path, text) in sources)
        {
            if (ComponentManifestScan.ProjectOf(path) is not { } project)
            {
                continue;
            }

            var ns = Regex.Match(text, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (!ns.Success)
            {
                continue;
            }

            foreach (Match m in Regex.Matches(text, @"\b(?:public|internal)\s+(?:(?:sealed|static|abstract|partial)\s+)*class\s+(\w+)", RegexOptions.CultureInvariant))
            {
                yield return ($"{ns.Groups[1].Value}.{m.Groups[1].Value}", project, text);
            }
        }
    }
}
