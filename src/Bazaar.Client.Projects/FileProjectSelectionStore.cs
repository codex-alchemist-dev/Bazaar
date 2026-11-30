using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bazaar.Client.Projects;

/// <summary>
/// Keeps the remembered project in one small JSON file, written to a temporary file and moved into place (the pattern of
/// <c>FilePreferenceStorage</c>). It holds no secret. A missing, unreadable or corrupt file reads as "nothing remembered".
/// </summary>
public sealed class FileProjectSelectionStore(string path) : IProjectSelectionStore
{
    private readonly string _path = !string.IsNullOrWhiteSpace(path) ? path : throw new ArgumentException("A path is required.", nameof(path));

    /// <inheritdoc />
    public Guid? Load()
    {
        try
        {
            var stored = JsonSerializer.Deserialize(File.ReadAllText(_path), ProjectSelectionJson.Default.StoredSelection);
            return stored?.ProjectId is { } text && Guid.TryParse(text, out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public bool Save(Guid projectId)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new StoredSelection(projectId.ToString("D")), ProjectSelectionJson.Default.StoredSelection));
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

internal sealed record StoredSelection(string? ProjectId);

[JsonSerializable(typeof(StoredSelection))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class ProjectSelectionJson : JsonSerializerContext;
