using System.Text.Json;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// The roster hires this module made, in <c>setup/team-roster.json</c> under the data root: <c>hired</c> (hire keys instantiated) and
/// <c>pending</c> (hire keys released but waiting for the owner's device-signed tool grant). The Talent Pool keeps no "instantiated" mark, so
/// without this a second apply would hire the same agents again. <see cref="HireLock"/> serialises every check-hire-mark sequence in the
/// process, so the setup step and the grant listener never both hire one key. Keys only; no names, prompts or agent ids. The older file
/// shape, a bare array of hired keys, is still read.
/// </summary>
public sealed class TeamRosterState(Func<string> dataRoot)
{
    /// <summary>Held around check, hire and mark, by the step and by the grant listener.</summary>
    public static SemaphoreSlim HireLock { get; } = new(1, 1);

    private string Path => System.IO.Path.Combine(dataRoot(), "setup", "team-roster.json");

    /// <summary>The hire keys already instantiated.</summary>
    public HashSet<string> Load() => Read().Hired;

    /// <summary>The hire keys waiting for the owner's signature.</summary>
    public HashSet<string> LoadPending() => Read().Pending;

    /// <summary>Records a hire key as instantiated and no longer pending, atomically.</summary>
    public void Add(string hireKey)
    {
        var (hired, pending) = Read();
        if (hired.Add(hireKey) | pending.Remove(hireKey))
        {
            Write(hired, pending);
        }
    }

    /// <summary>Records a hire key as waiting for the owner's signature (unless already hired), atomically.</summary>
    public void AddPending(string hireKey)
    {
        var (hired, pending) = Read();
        if (!hired.Contains(hireKey) && pending.Add(hireKey))
        {
            Write(hired, pending);
        }
    }

    private (HashSet<string> Hired, HashSet<string> Pending) Read()
    {
        var hired = new HashSet<string>(StringComparer.Ordinal);
        var pending = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(Path))
        {
            return (hired, pending);
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path));
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                Fill(hired, root);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("hired", out var h) && h.ValueKind == JsonValueKind.Array)
                {
                    Fill(hired, h);
                }

                if (root.TryGetProperty("pending", out var p) && p.ValueKind == JsonValueKind.Array)
                {
                    Fill(pending, p);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // A damaged file is treated as empty: a second hire is refused by the pool's own checks, never silently allowed here.
            return (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        }

        return (hired, pending);
    }

    private static void Fill(HashSet<string> into, JsonElement array)
    {
        foreach (var e in array.EnumerateArray())
        {
            if (e.GetString() is { Length: > 0 } key)
            {
                into.Add(key);
            }
        }
    }

    private void Write(HashSet<string> hired, HashSet<string> pending)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp-" + Guid.NewGuid().ToString("N");
        using (var stream = File.Create(temp))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            WriteArray(writer, "hired", hired);
            WriteArray(writer, "pending", pending);
            writer.WriteEndObject();
        }

        File.Move(temp, Path, overwrite: true);
    }

    private static void WriteArray(Utf8JsonWriter writer, string name, HashSet<string> keys)
    {
        writer.WriteStartArray(name);
        foreach (var key in keys.Order(StringComparer.Ordinal))
        {
            writer.WriteStringValue(key);
        }

        writer.WriteEndArray();
    }
}
