using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.InstalledModules;

/// <summary>
/// The file store: <c>installed-modules.json</c> beside the data directory (owner decision 2026-11-30). Shape:
/// <c>{"revision":N,"modules":{"id":true|false}}</c>. Writes are atomic (temp file, then move) and compare-and-set on the revision.
/// </summary>
public sealed class InstalledModulesFile(string path) : IInstalledModulesStore
{
    private readonly object _gate = new();

    /// <summary>The file name inside the directory the host names.</summary>
    public const string FileName = "installed-modules.json";

    /// <summary>
    /// Where the host keeps the file: <c>Bazaar:InstalledModules:Path</c> when set, else beside the data directory
    /// (<c>Bazaar:Ops:DataDirectory</c>, then <c>Bazaar:Host:BootRoot</c>), else the application base directory.
    /// </summary>
    public static string Locate(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var explicitPath = configuration["Bazaar:InstalledModules:Path"];
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return explicitPath;
        }

        var dir = configuration["Bazaar:Ops:DataDirectory"] ?? configuration["Bazaar:Host:BootRoot"] ?? AppContext.BaseDirectory;
        return Path.Combine(dir, FileName);
    }

    /// <inheritdoc />
    public InstalledModulesState Read()
    {
        lock (_gate)
        {
            return ReadLocked();
        }
    }

    /// <inheritdoc />
    public InstalledModulesState? TryWrite(IReadOnlyDictionary<string, bool> choices, long expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(choices);
        lock (_gate)
        {
            if (ReadLocked().Revision != expectedRevision)
            {
                return null;
            }

            var modules = new JsonObject();
            foreach (var (id, enabled) in choices.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                modules[id] = enabled;
            }

            var next = expectedRevision + 1;
            var root = new JsonObject { ["revision"] = next, ["modules"] = modules };
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            return new InstalledModulesState(next, new Dictionary<string, bool>(choices));
        }
    }

    /// <summary>The file text for <paramref name="choices"/> at <paramref name="revision"/>, as <see cref="TryWrite"/> would write it.</summary>
    public static string Render(long revision, IReadOnlyDictionary<string, bool> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var modules = new JsonObject();
        foreach (var (id, enabled) in choices.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            modules[id] = enabled;
        }

        return new JsonObject { ["revision"] = revision, ["modules"] = modules }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private InstalledModulesState ReadLocked()
    {
        if (!File.Exists(path))
        {
            return InstalledModulesState.Empty;
        }

        var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
                   ?? throw new InvalidDataException($"{path} is not a JSON object.");
        var revision = root["revision"]?.GetValue<long>() ?? 0;
        var choices = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (root["modules"] is JsonObject modules)
        {
            foreach (var (id, value) in modules)
            {
                choices[id] = value?.GetValue<bool>() ?? throw new InvalidDataException($"{path}: '{id}' must be true or false.");
            }
        }

        return new InstalledModulesState(revision, choices);
    }
}
