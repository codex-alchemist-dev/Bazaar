using System.Security.Cryptography;
using Bazaar.CodeGraph;

namespace Bazaar.Server.CodeGraph;

/// <summary>
/// Builds the file graph of one project from its working tree (docs/design/code-project-graph.md). Reads files, never writes,
/// never follows links out of the root, and refuses (rather than silently cuts) a tree over the file cap.
/// </summary>
public sealed class CodeGraphBuilder(CodeGraphSettings settings, ICodeProjectRoots roots, TimeProvider? time = null) : ICodeGraphProvider
{
    private static readonly Dictionary<string, string> _languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",
        [".csproj"] = "msbuild",
        [".props"] = "msbuild",
        [".targets"] = "msbuild",
        [".sln"] = "solution",
        [".slnx"] = "solution",
        [".md"] = "markdown",
        [".json"] = "json",
        [".xml"] = "xml",
        [".yml"] = "yaml",
        [".yaml"] = "yaml",
        [".toml"] = "toml",
        [".sql"] = "sql",
        [".ps1"] = "powershell",
        [".sh"] = "shell",
        [".lua"] = "lua",
        [".luau"] = "lua",
        [".gd"] = "gdscript",
        [".ts"] = "typescript",
        [".js"] = "javascript",
        [".py"] = "python",
        [".rs"] = "rust",
        [".axaml"] = "xaml",
        [".xaml"] = "xaml",
        [".razor"] = "razor",
        [".txt"] = "text",
    };

    /// <inheritdoc />
    public Task<CodeProjectGraph?> GetAsync(string project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        return roots.Resolve(project) is { } root
            ? Task.FromResult<CodeProjectGraph?>(Build(project, root, cancellationToken))
            : Task.FromResult<CodeProjectGraph?>(null);
    }

    /// <summary>Builds the graph for a root directory.</summary>
    public CodeProjectGraph Build(string project, string root, CancellationToken cancellationToken = default)
    {
        var rootInfo = new DirectoryInfo(root);
        if (!rootInfo.Exists)
        {
            throw new DirectoryNotFoundException("The project root does not exist.");
        }

        var files = new List<CodeFile>();
        var facts = new Dictionary<string, CSharpFileFacts>(StringComparer.Ordinal);
        foreach (var (path, info) in Walk(rootInfo, cancellationToken))
        {
            if (files.Count >= settings.MaxFiles)
            {
                throw new CodeGraphTooLargeException(settings.MaxFiles);
            }

            var language = _languages.GetValueOrDefault(info.Extension, "other");
            if (language == "csharp" && info.Length <= settings.MaxFileBytes)
            {
                var bytes = File.ReadAllBytes(info.FullName);
                var text = System.Text.Encoding.UTF8.GetString(bytes);
                var fact = CSharpExtractor.Extract(text);
                facts[path] = fact;
                files.Add(new CodeFile(path, language, info.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), [.. fact.Declared.Select(d => d.Name).Distinct(StringComparer.Ordinal)]));
            }
            else
            {
                files.Add(new CodeFile(path, language, info.Length, null, []));
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return new CodeProjectGraph(project, files, Resolve(facts), (time ?? TimeProvider.System).GetUtcNow());
    }

    /// <summary>Resolves used names to declaring files (docs/design/code-project-graph.md, Extraction rules 1 to 4).</summary>
    internal static List<CodeReference> Resolve(IReadOnlyDictionary<string, CSharpFileFacts> facts)
    {
        var declaring = new Dictionary<string, List<(string Path, string Namespace)>>(StringComparer.Ordinal);
        foreach (var (path, fact) in facts.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            foreach (var d in fact.Declared)
            {
                if (!declaring.TryGetValue(d.Name, out var list))
                {
                    declaring[d.Name] = list = [];
                }

                list.Add((path, d.Namespace));
            }
        }

        var best = new Dictionary<(string From, string To), CodeReferenceConfidence>();
        foreach (var (path, fact) in facts)
        {
            var scope = new HashSet<string>(StringComparer.Ordinal) { string.Empty };
            foreach (var ns in fact.Namespaces.Concat(fact.Usings))
            {
                scope.Add(ns);
            }

            foreach (var ns in fact.Namespaces)
            {
                for (var i = ns.LastIndexOf('.'); i > 0; i = ns.LastIndexOf('.', i - 1))
                {
                    scope.Add(ns[..i]);
                }
            }

            foreach (var name in fact.UsedNames)
            {
                if (!declaring.TryGetValue(name, out var candidates) || candidates.Any(c => c.Path == path))
                {
                    continue;
                }

                var inScope = candidates.Where(c => scope.Contains(c.Namespace)).ToList();
                var narrowed = inScope.Count > 0;
                var picked = narrowed ? inScope : candidates;
                var distinct = picked.Select(c => c.Path).Distinct(StringComparer.Ordinal).ToList();
                if (distinct.Count > 3)
                {
                    continue;
                }

                var confidence = distinct.Count > 1 ? CodeReferenceConfidence.Ambiguous
                    : narrowed && candidates.Count == 1 ? CodeReferenceConfidence.Extracted
                    : CodeReferenceConfidence.Inferred;

                foreach (var target in distinct)
                {
                    var key = (path, target);
                    if (!best.TryGetValue(key, out var existing) || confidence < existing)
                    {
                        best[key] = confidence;
                    }
                }
            }
        }

        return [.. best
            .OrderBy(e => e.Key.From, StringComparer.Ordinal).ThenBy(e => e.Key.To, StringComparer.Ordinal)
            .Select(e => new CodeReference(e.Key.From, e.Key.To, e.Value))];
    }

    private IEnumerable<(string Path, FileInfo Info)> Walk(DirectoryInfo root, CancellationToken ct)
    {
        var excluded = new HashSet<string>(settings.ExcludeDirectories, StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<DirectoryInfo>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            foreach (var sub in dir.EnumerateDirectories())
            {
                if (sub.LinkTarget is not null || sub.Name.StartsWith('.') || excluded.Contains(sub.Name))
                {
                    continue;
                }

                stack.Push(sub);
            }

            foreach (var file in dir.EnumerateFiles())
            {
                if (file.LinkTarget is not null || !_languages.ContainsKey(file.Extension))
                {
                    continue;
                }

                yield return (Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/'), file);
            }
        }
    }
}
