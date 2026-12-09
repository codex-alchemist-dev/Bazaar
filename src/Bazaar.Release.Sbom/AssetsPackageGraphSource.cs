using System.Text.Json;
using System.Xml.Linq;

namespace Bazaar.Release.Sbom;

/// <summary>
/// Reads the locked package graph from restore output: every <c>project.assets.json</c> under the configured roots. Central package
/// management pins the versions, so the restored graph is the locked graph. A package seen in several projects is listed once. The
/// licence comes from the package's <c>.nuspec</c> in the package folder when it is there. It throws when no graph is found, so a build
/// with nothing to list fails instead of shipping an empty SBOM.
/// </summary>
public sealed class AssetsPackageGraphSource(IReadOnlyList<string> roots) : IPackageGraphSource
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SbomComponent>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<(string, string), SbomComponent>();
        var files = 0;
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(root, "project.assets.json", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                files++;
                Read(file, found);
            }
        }

        if (files == 0)
        {
            throw new SbomException("no restore output (project.assets.json) was found under the configured roots");
        }

        if (found.Count == 0)
        {
            throw new SbomException("the restore output lists no packages");
        }

        return ValueTask.FromResult<IReadOnlyList<SbomComponent>>([.. found.Values]);
    }

    private static void Read(string file, Dictionary<(string, string), SbomComponent> found)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var folders = doc.RootElement.TryGetProperty("packageFolders", out var pf) && pf.ValueKind == JsonValueKind.Object
                ? pf.EnumerateObject().Select(p => p.Name).ToArray() : [];
            if (!doc.RootElement.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var lib in libs.EnumerateObject())
            {
                if (!lib.Value.TryGetProperty("type", out var type) || type.GetString() != "package")
                {
                    continue;
                }

                var slash = lib.Name.IndexOf('/', StringComparison.Ordinal);
                if (slash <= 0)
                {
                    continue;
                }

                var name = lib.Name[..slash];
                var version = lib.Name[(slash + 1)..];
                if (found.ContainsKey((name.ToLowerInvariant(), version)))
                {
                    continue;
                }

                var sha = lib.Value.TryGetProperty("sha512", out var s) ? s.GetString() : null;
                var rel = lib.Value.TryGetProperty("path", out var p) ? p.GetString() : null;
                found[(name.ToLowerInvariant(), version)] = new SbomComponent(
                    name, version, $"pkg:nuget/{Uri.EscapeDataString(name)}@{Uri.EscapeDataString(version)}", sha, rel is null ? null : Licence(folders, rel, name));
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new SbomException($"cannot read the restore output {Path.GetFileName(file)}: {e.Message}");
        }
    }

    private static string? Licence(string[] folders, string relative, string name)
    {
        foreach (var folder in folders)
        {
            var nuspec = Path.Combine(folder, relative, name.ToLowerInvariant() + ".nuspec");
            if (!File.Exists(nuspec))
            {
                continue;
            }

            try
            {
                var licence = XDocument.Load(nuspec).Descendants().FirstOrDefault(e => e.Name.LocalName == "license" && (string?)e.Attribute("type") == "expression");
                return licence?.Value is { Length: > 0 } v ? v.Trim() : null;
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
        }

        return null;
    }
}
