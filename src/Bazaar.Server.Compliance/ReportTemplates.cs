using System.Reflection;
using System.Text.Json;

namespace Bazaar.Server.Compliance;

/// <summary>One section of a report template. <see cref="Source"/> names what fills it, or <c>static</c> for text only.</summary>
/// <param name="Id">Section id, unique in a template.</param>
/// <param name="Title">Section title.</param>
/// <param name="Source">One of <see cref="ReportTemplates.Sources"/>.</param>
/// <param name="Text">Introductory text.</param>
internal sealed record TemplateSection(string Id, string Title, string Source, string Text);

/// <summary>A report template as data (doc 48 section 12: templates are data, so an operator can add a jurisdiction overlay).</summary>
internal sealed record ReportTemplate(string Id, int Version, string Title, string Scope, IReadOnlyList<TemplateSection> Sections);

/// <summary>The result of merging overlays into a template: the merged template plus what was merged or skipped.</summary>
internal sealed record MergedTemplate(ReportTemplate Template, IReadOnlyList<string> Notes);

/// <summary>
/// Loads the embedded, versioned report templates and merges operator overlays. An overlay can only add sections and notes: it cannot remove
/// a section, change the disclaimer or replace an id. A file that does not parse or does not fit is skipped and named in the notes; it never
/// stops report generation.
/// </summary>
internal static class ReportTemplates
{
    public const string Static = "static";
    public const string Inventory = "inventory";
    public const string Retention = "retention";
    public const string Processors = "processors";
    public const string DsrHandling = "dsr-handling";
    public const string ErasureProofs = "erasure-proofs";
    public const string AuditChain = "audit-chain";
    public const string Incidents = "incidents";
    public const string AccessReviews = "access-reviews";

    /// <summary>The closed set of section sources. Template and overlay data can only use these.</summary>
    public static IReadOnlyList<string> Sources { get; } =
        [Static, Inventory, Retention, Processors, DsrHandling, ErasureProofs, AuditChain, Incidents, AccessReviews];

    private const string _resourcePrefix = "compliance-templates/";
    private const long _maxOverlayBytes = 256 * 1024;

    private static readonly Lazy<IReadOnlyList<ReportTemplate>> _embedded = new(() => LoadEmbedded());

    public static IReadOnlyList<ReportTemplate> Embedded => _embedded.Value;

    private static List<ReportTemplate> LoadEmbedded()
    {
        var assembly = typeof(ReportTemplates).Assembly;
        var list = new List<ReportTemplate>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(_resourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var doc = JsonDocument.Parse(stream);
            list.Add(ParseTemplate(doc.RootElement));
        }

        return list;
    }

    private static ReportTemplate ParseTemplate(JsonElement root) => new(
        Str(root, "id"),
        root.GetProperty("version").GetInt32(),
        Str(root, "title"),
        Str(root, "scope"),
        ParseSections(root));

    private static List<TemplateSection> ParseSections(JsonElement root)
    {
        var sections = new List<TemplateSection>();
        if (root.TryGetProperty("sections", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in array.EnumerateArray())
            {
                var source = Str(s, "source");
                if (!Sources.Contains(source, StringComparer.Ordinal))
                    throw new FormatException($"Unknown section source '{source}'.");
                sections.Add(new TemplateSection(Str(s, "id"), Str(s, "title"), source, s.TryGetProperty("text", out var t) ? t.GetString() ?? string.Empty : string.Empty));
            }
        }

        return sections;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!
            : throw new FormatException($"Missing text '{name}'.");

    /// <summary>Merges every valid overlay file in <paramref name="directory"/> whose <c>template</c> is this template. A blank directory means none.</summary>
    public static MergedTemplate Merge(ReportTemplate template, string? directory)
    {
        var notes = new List<string>();
        if (string.IsNullOrWhiteSpace(directory))
            return new MergedTemplate(template, notes);
        if (!Directory.Exists(directory))
        {
            notes.Add("overlay directory not found; no overlays merged");
            return new MergedTemplate(template, notes);
        }

        var sections = template.Sections.ToList();
        var ids = sections.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(file);
            try
            {
                if (new FileInfo(file).Length > _maxOverlayBytes)
                {
                    notes.Add($"overlay file '{fileName}' skipped: too large");
                    continue;
                }

                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                if (Str(root, "template") != template.Id)
                    continue;
                var overlayId = Str(root, "overlay");
                var added = 0;
                foreach (var s in ParseSections(root))
                {
                    if (!ids.Add(s.Id))
                    {
                        notes.Add($"overlay '{overlayId}' section '{s.Id}' skipped: id already used");
                        continue;
                    }

                    sections.Add(s with { Title = $"{s.Title} (overlay: {overlayId})" });
                    added++;
                }

                if (root.TryGetProperty("notes", out var noteArray) && noteArray.ValueKind == JsonValueKind.Array)
                {
                    var noteId = "overlay-" + overlayId + "-notes";
                    if (ids.Add(noteId))
                    {
                        var text = string.Join("\n", noteArray.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()));
                        sections.Add(new TemplateSection(noteId, $"Notes (overlay: {overlayId})", Static, text));
                        added++;
                    }
                }

                notes.Add($"overlay '{overlayId}' merged ({added} sections)");
            }
            catch (Exception ex) when (ex is JsonException or FormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                notes.Add($"overlay file '{fileName}' skipped: invalid");
            }
        }

        return new MergedTemplate(template with { Sections = sections }, notes);
    }

    /// <summary>The assembly that holds the templates. Exposed for tests.</summary>
    internal static Assembly Assembly => typeof(ReportTemplates).Assembly;
}
