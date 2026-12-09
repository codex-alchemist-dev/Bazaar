namespace Bazaar.Testing.ModuleContracts;

/// <summary>One cell of the compatibility matrix: a module version that passed on a server build, API version and dependency set.</summary>
/// <param name="Module">Module id.</param>
/// <param name="ModuleVersion">Module SemVer as published.</param>
/// <param name="ServerBuild">Server build version string.</param>
/// <param name="ApiVersion">Module API version the module targets.</param>
/// <param name="Dependencies">Dependency id to version, for example <c>postgresql=18.6.0</c>.</param>
/// <param name="Passed">Whether the contract suite passed for this combination.</param>
public sealed record MatrixEntry(
    string Module,
    string ModuleVersion,
    string ServerBuild,
    ModuleApiVersion ApiVersion,
    IReadOnlyDictionary<string, string> Dependencies,
    bool Passed);

/// <summary>
/// Renders the module manager's compatibility matrix (doc 49 section 8) as Markdown. Output is stable: rows are sorted
/// by module, module version, server build and API version, and dependencies are sorted by id, so the same inputs
/// always give the same bytes. Pure.
/// </summary>
public static class CompatibilityMatrix
{
    public const string HeaderLine = "| Module | Module version | Server build | API | Dependencies | Passed |";

    public static string Render(IEnumerable<MatrixEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var sb = new System.Text.StringBuilder();
        sb.Append(HeaderLine).Append('\n');
        sb.Append("| --- | --- | --- | --- | --- | --- |").Append('\n');

        var rows = entries
            .OrderBy(e => e.Module, StringComparer.Ordinal)
            .ThenBy(e => e.ModuleVersion, StringComparer.Ordinal)
            .ThenBy(e => e.ServerBuild, StringComparer.Ordinal)
            .ThenBy(e => e.ApiVersion);

        foreach (var e in rows)
        {
            var deps = e.Dependencies.Count == 0
                ? "none"
                : string.Join("; ", e.Dependencies.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
            sb.Append("| ").Append(e.Module)
              .Append(" | ").Append(e.ModuleVersion)
              .Append(" | ").Append(e.ServerBuild)
              .Append(" | ").Append(e.ApiVersion)
              .Append(" | ").Append(deps)
              .Append(" | ").Append(e.Passed ? "yes" : "no")
              .Append(" |\n");
        }

        return sb.ToString();
    }
}
