namespace Bazaar.CodeGraph;

/// <summary>How sure the extractor is that one file refers to another (docs/design/code-project-graph.md, Extraction). Lower is stronger.</summary>
public enum CodeReferenceConfidence
{
    /// <summary>One declaring file, and its namespace is in scope of the referring file.</summary>
    Extracted = 0,

    /// <summary>One candidate after narrowing, but the name resolution is heuristic.</summary>
    Inferred = 1,

    /// <summary>Two or three files declare the name and none could be ruled out.</summary>
    Ambiguous = 2,
}

/// <summary>One file of a code project. <see cref="Path"/> is relative to the project root and uses '/' separators.</summary>
/// <param name="Path">The node id.</param>
/// <param name="Language">Language tag such as <c>csharp</c>, <c>markdown</c>, <c>json</c>; <c>other</c> when unknown.</param>
/// <param name="Bytes">File size.</param>
/// <param name="Sha256">Hex SHA-256 of the content, set for files an extractor read; null otherwise.</param>
/// <param name="DeclaredTypes">Type names the file declares (empty for files without an extractor).</param>
public sealed record CodeFile(string Path, string Language, long Bytes, string? Sha256, IReadOnlyList<string> DeclaredTypes);

/// <summary><see cref="From"/> refers to <see cref="To"/> (both project-relative paths).</summary>
public sealed record CodeReference(string From, string To, CodeReferenceConfidence Confidence);

/// <summary>The derived file graph of one project. Not a source of truth: it is rebuilt from the working tree.</summary>
public sealed record CodeProjectGraph(string Project, IReadOnlyList<CodeFile> Files, IReadOnlyList<CodeReference> References, DateTimeOffset BuiltAt);

/// <summary>Which way a blast-radius query follows references.</summary>
public enum BlastDirection
{
    /// <summary>Files that refer to the changed files, transitively: what a change can break.</summary>
    Dependents,

    /// <summary>Files the changed files rely on, transitively.</summary>
    Dependencies,

    /// <summary>Both.</summary>
    Both,
}

/// <summary>A blast-radius question.</summary>
public sealed record BlastRadiusRequest(string Project, IReadOnlyList<string> Files, BlastDirection Direction = BlastDirection.Dependents, int MaxDepth = 3, int MaxNodes = 200);

/// <summary>A file reached from the changed files.</summary>
/// <param name="Path">Project-relative path.</param>
/// <param name="Depth">Reference hops from the nearest changed file (at least 1).</param>
/// <param name="Via">The file it was reached through.</param>
/// <param name="Direction">Whether it is a dependent or a dependency.</param>
/// <param name="Confidence">The weakest confidence along the path to the changed file.</param>
public sealed record AffectedFile(string Path, int Depth, string Via, BlastDirection Direction, CodeReferenceConfidence Confidence);

/// <summary>The answer to a blast-radius question.</summary>
/// <param name="Affected">Reached files, nearest first, then by path.</param>
/// <param name="UnknownFiles">Requested files that are not in the graph.</param>
/// <param name="CycleFiles">Reached files that lie on a reference cycle.</param>
/// <param name="Truncated">A depth or node cap cut the result.</param>
public sealed record BlastRadiusResult(
    IReadOnlyList<string> Roots,
    IReadOnlyList<AffectedFile> Affected,
    IReadOnlyList<string> UnknownFiles,
    IReadOnlyList<string> CycleFiles,
    bool Truncated,
    int FileCount,
    int ReferenceCount);

/// <summary>Resolves a configured project id to its working-tree root. Unknown ids return null (fail closed).</summary>
public interface ICodeProjectRoots
{
    /// <summary>The absolute root of the project, or null when the id is not configured.</summary>
    string? Resolve(string project);
}

/// <summary>Builds or returns the file graph of a project.</summary>
public interface ICodeGraphProvider
{
    /// <summary>The graph, or null when the project id is not configured.</summary>
    /// <exception cref="CodeGraphTooLargeException">The project has more files than the configured cap.</exception>
    Task<CodeProjectGraph?> GetAsync(string project, CancellationToken cancellationToken = default);
}

/// <summary>Answers "what is affected if these files change?".</summary>
public interface IBlastRadiusService
{
    /// <summary>The blast radius, or null when the project id is not configured. A decline from the graph kernel throws <see cref="CodeGraphUnavailableException"/>.</summary>
    Task<BlastRadiusResult?> QueryAsync(BlastRadiusRequest request, CancellationToken cancellationToken = default);
}

/// <summary>The project has more files than the configured cap; the build is refused rather than cut.</summary>
public sealed class CodeGraphTooLargeException(int limit) : InvalidOperationException($"The project has more than {limit} files.");

/// <summary>The graph kernel declined the query.</summary>
public sealed class CodeGraphUnavailableException(string reason) : InvalidOperationException($"The graph kernel declined: {reason}.");
