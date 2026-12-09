using System.Text.Json;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// The hire keys this step already instantiated, in <c>setup/team-roster.json</c> under the data root. The Talent Pool keeps no
/// "instantiated" mark, so without this a second apply would hire the same agents again. Keys only; no names, prompts or agent ids.
/// </summary>
public sealed class TeamRosterState(Func<string> dataRoot)
{
    private string Path => System.IO.Path.Combine(dataRoot(), "setup", "team-roster.json");

    /// <summary>The recorded hire keys.</summary>
    public HashSet<string> Load()
    {
        if (!File.Exists(Path))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path));
            return new HashSet<string>(document.RootElement.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(k => k.Length > 0), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // A damaged file is treated as empty: a second hire is refused by the pool's own checks, never silently allowed here.
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Records one more hire key, atomically.</summary>
    public void Add(string hireKey)
    {
        var keys = Load();
        if (!keys.Add(hireKey))
        {
            return;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp-" + Guid.NewGuid().ToString("N");
        using (var stream = File.Create(temp))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var key in keys.Order(StringComparer.Ordinal))
            {
                writer.WriteStringValue(key);
            }

            writer.WriteEndArray();
        }

        File.Move(temp, Path, overwrite: true);
    }
}
