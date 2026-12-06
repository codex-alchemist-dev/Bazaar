using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CodeGraph;

/// <summary>Operator settings (docs/design/code-project-graph.md, Settings [PROPOSED]). Shipped defaults are safe; a bad value fails the start.</summary>
public sealed record CodeGraphSettings
{
    public int MaxFiles { get; init; } = 50_000;

    public int MaxFileBytes { get; init; } = 1_048_576;

    public int MaxBlastNodes { get; init; } = 500;

    /// <summary>Directory names skipped at any depth. A name starting with '.' is always skipped.</summary>
    public IReadOnlyList<string> ExcludeDirectories { get; init; } = [".git", "bin", "obj", "node_modules"];

    /// <summary>Project id to absolute root.</summary>
    public IReadOnlyDictionary<string, string> Projects { get; init; } = new Dictionary<string, string>();

    public static CodeGraphSettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Bazaar:CodeGraph");
        var defaults = new CodeGraphSettings();
        var projects = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in section.GetSection("Projects").GetChildren())
        {
            if (child["Root"] is { Length: > 0 } root && Path.IsPathRooted(root))
            {
                projects[child.Key] = root;
            }
            else
            {
                throw new InvalidOperationException($"Bazaar:CodeGraph:Projects:{child.Key}:Root must be an absolute path.");
            }
        }

        var exclude = section.GetSection("ExcludeDirectories").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0).ToArray();
        return new CodeGraphSettings
        {
            MaxFiles = Number(section, "MaxFiles", defaults.MaxFiles, 1, 1_000_000),
            MaxFileBytes = Number(section, "MaxFileBytes", defaults.MaxFileBytes, 1, 64 * 1024 * 1024),
            MaxBlastNodes = Number(section, "MaxBlastNodes", defaults.MaxBlastNodes, 1, 100_000),
            ExcludeDirectories = exclude.Length > 0 ? exclude : defaults.ExcludeDirectories,
            Projects = projects,
        };
    }

    private static int Number(IConfigurationSection section, string key, int fallback, int min, int max) =>
        section[key] is { Length: > 0 } text
            ? int.TryParse(text, out var value) && value >= min && value <= max
                ? value
                : throw new InvalidOperationException($"Bazaar:CodeGraph:{key} must be a whole number from {min} to {max}.")
            : fallback;
}

/// <summary><see cref="Bazaar.CodeGraph.ICodeProjectRoots"/> over <see cref="CodeGraphSettings.Projects"/>.</summary>
public sealed class ConfiguredProjectRoots(CodeGraphSettings settings) : Bazaar.CodeGraph.ICodeProjectRoots
{
    public string? Resolve(string project) => project is not null && settings.Projects.TryGetValue(project, out var root) ? root : null;
}
