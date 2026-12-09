using System.Text.Json;

namespace Bazaar.Server.Compliance;

/// <summary>
/// The scope statements of the access report (doc 48 section 12, PROPOSED), read from the embedded <c>AccessReport/scope-notes.json</c> so the
/// wording is data, not code. The file is part of the build: a missing or malformed file is a build defect, so loading throws rather than
/// letting a report go out without its exclusion statement (fail closed).
/// </summary>
internal static class AccessReportScopeNotes
{
    private const string _resource = "compliance-access/scope-notes.json";

    private static readonly Lazy<IReadOnlyList<string>> _embedded = new(() => Load());

    /// <summary>The statements, never empty.</summary>
    public static IReadOnlyList<string> Embedded => _embedded.Value;

    private static List<string> Load()
    {
        using var stream = typeof(AccessReportScopeNotes).Assembly.GetManifestResourceStream(_resource)
            ?? throw new InvalidOperationException($"The embedded resource '{_resource}' is missing.");
        using var doc = JsonDocument.Parse(stream);
        var notes = new List<string>();
        if (doc.RootElement.TryGetProperty("notes", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    notes.Add(item.GetString()!);
            }
        }

        return notes.Count > 0 ? notes : throw new InvalidOperationException($"The embedded resource '{_resource}' holds no notes.");
    }
}
