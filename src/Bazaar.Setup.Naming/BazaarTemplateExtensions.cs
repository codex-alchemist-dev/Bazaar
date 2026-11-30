using System.Text.Json;
using System.Text.RegularExpressions;
using Cdax.Setup;

namespace Bazaar.Setup.Naming;

/// <summary>
/// Bazaar's template sections (doc 45 section 1.8): GC types, Kanban columns, calendar and quota presets, Soul presets. Module.Setup
/// no longer knows them; each is an extension under the template's <c>extensions</c> object. Rules and messages are unchanged from the
/// earlier typed template. Parsing walks <see cref="JsonElement"/> by hand, so nothing here needs reflection.
/// </summary>
internal static partial class BazaarTemplateRules
{
    private const int _maxColumnLength = 40;
    private const int _maxColumns = 20;
    private const int _maxPresetValueLength = 256;
    private const int _maxPresetKeys = 64;

    /// <summary>The most entries in one list section.</summary>
    public const int MaxListEntries = 64;

    /// <summary>The most presets in one preset section.</summary>
    public const int MaxPresets = 64;

    /// <summary>A lower-case slug of up to 63 characters.</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();

    /// <summary>A preset key: a letter, then letters, digits, dots, dashes or underscores.</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PresetKeyRegex();

    public static bool IsSlug(string text) => SlugRegex().IsMatch(text);

    /// <summary>A set of slugs: an array of strings, each a slug and listed once.</summary>
    public static void ValidateSlugList(JsonElement value, string path, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            issues.Add(Error(path, "must be a list."));
            return;
        }

        if (value.GetArrayLength() > MaxListEntries)
        {
            issues.Add(Error(path, $"must list at most {MaxListEntries} entries."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var itemPath = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.String)
            {
                issues.Add(Error(itemPath, "must be a string."));
            }
            else if (!IsSlug(item.GetString() ?? string.Empty))
            {
                issues.Add(Error(itemPath, "must be a lower-case slug, up to 63 characters."));
            }
            else if (!seen.Add(item.GetString()!))
            {
                issues.Add(Error(itemPath, "is listed more than once."));
            }
        }
    }

    public static void ValidateKanban(JsonElement value, string path, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            issues.Add(Error(path, "must be a list."));
            return;
        }

        if (value.GetArrayLength() is 0 or > _maxColumns)
        {
            issues.Add(Error(path, $"must list 1 to {_maxColumns} columns."));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var itemPath = $"{path}[{i++}]";
            var column = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(column) || column.Length > _maxColumnLength || column.Any(char.IsControl))
            {
                issues.Add(Error(itemPath, $"must be 1 to {_maxColumnLength} characters with no control characters."));
                continue;
            }

            if (string.Equals(column, BazaarTemplateSections.BlockedColumn, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(Error(itemPath, "is not a column: Blocked is marked automatically (doc 12), so remove it from the list."));
                continue;
            }

            if (!seen.Add(column))
            {
                issues.Add(Error(itemPath, "is listed more than once; column names are unique, ignoring case."));
            }
        }
    }

    /// <summary>Calendar and quota presets (doc 24, doc 09): a named preset, opaque keys, scalar values.</summary>
    public static void ValidatePresets(JsonElement value, string section, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            issues.Add(Error(section, "must be an object of presets."));
            return;
        }

        var presets = value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        if (presets.Count > MaxPresets)
        {
            issues.Add(Error(section, $"must hold at most {MaxPresets} presets."));
        }

        foreach (var preset in presets)
        {
            var presetPath = section + "." + preset.Name;
            if (!IsSlug(preset.Name))
            {
                issues.Add(Error(presetPath, "must be a lower-case slug, up to 63 characters."));
                continue;
            }

            if (preset.Value.ValueKind != JsonValueKind.Object)
            {
                issues.Add(Error(presetPath, "must be an object of keys."));
                continue;
            }

            var keys = preset.Value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
            if (keys.Count is 0 or > _maxPresetKeys)
            {
                issues.Add(Error(presetPath, $"must hold 1 to {_maxPresetKeys} keys."));
            }

            foreach (var key in keys)
            {
                var keyPath = presetPath + "." + key.Name;
                if (!PresetKeyRegex().IsMatch(key.Name))
                {
                    issues.Add(Error(keyPath, "must be a letter, then letters, digits, dots, dashes or underscores, up to 64 characters."));
                }
                else if (!IsScalar(key.Value))
                {
                    issues.Add(Error(keyPath, "must be a string, a number or a boolean."));
                }
            }
        }
    }

    private static bool IsScalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => true,
        JsonValueKind.True or JsonValueKind.False => true,
        JsonValueKind.String => (value.GetString() ?? string.Empty).Length <= _maxPresetValueLength,
        _ => false,
    };

    private static SetupValidationIssue Error(string path, string message) => new(SetupIssueSeverity.Error, path, message);
}

/// <summary>The template extension for <c>extensions.gcTypes</c>: a set of lower-case slugs.</summary>
public sealed class GcTypesTemplateExtension : ISetupTemplateExtension
{
    /// <summary>The extension key.</summary>
    public const string KeyName = "gcTypes";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues) => BazaarTemplateRules.ValidateSlugList(value, path, issues);
}

/// <summary>The template extension for <c>extensions.soulPresets</c>: a set of lower-case slugs.</summary>
public sealed class SoulPresetsTemplateExtension : ISetupTemplateExtension
{
    /// <summary>The extension key.</summary>
    public const string KeyName = "soulPresets";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues) => BazaarTemplateRules.ValidateSlugList(value, path, issues);
}

/// <summary>The template extension for <c>extensions.kanbanColumns</c>: 1 to 20 unique column names, never Blocked.</summary>
public sealed class KanbanColumnsTemplateExtension : ISetupTemplateExtension
{
    /// <summary>The extension key.</summary>
    public const string KeyName = "kanbanColumns";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues) => BazaarTemplateRules.ValidateKanban(value, path, issues);
}

/// <summary>The template extension for <c>extensions.calendarPresets</c>.</summary>
public sealed class CalendarPresetsTemplateExtension : ISetupTemplateExtension
{
    /// <summary>The extension key.</summary>
    public const string KeyName = "calendarPresets";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues) => BazaarTemplateRules.ValidatePresets(value, path, issues);
}

/// <summary>The template extension for <c>extensions.quotaPresets</c>.</summary>
public sealed class QuotaPresetsTemplateExtension : ISetupTemplateExtension
{
    /// <summary>The extension key.</summary>
    public const string KeyName = "quotaPresets";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues) => BazaarTemplateRules.ValidatePresets(value, path, issues);
}

/// <summary>Reads Bazaar's own template sections out of a loaded <see cref="SetupTemplate"/>, with the shipped defaults when a key is absent.</summary>
public static class BazaarTemplateSections
{
    /// <summary>The status Kanban marks automatically (doc 12). A template may not list it as a column.</summary>
    public const string BlockedColumn = "Blocked";

    /// <summary>The Kanban columns used when a template does not list any (doc 45 section 1.8).</summary>
    public static readonly string[] DefaultKanbanColumns = ["Backlog", "Ready", "In progress", "Review", "Done"];

    /// <summary>The GC types the template lists, sorted and de-duplicated; empty when absent.</summary>
    public static List<string> GcTypes(SetupTemplate template) => Set(template, GcTypesTemplateExtension.KeyName);

    /// <summary>The Kanban columns in the template's order, or <see cref="DefaultKanbanColumns"/> when absent.</summary>
    public static List<string> KanbanColumns(SetupTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Extensions.TryGetValue(KanbanColumnsTemplateExtension.KeyName, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Select(item => item.GetString() ?? string.Empty)]
            : [.. DefaultKanbanColumns];
    }

    /// <summary>The Soul presets the template lists, sorted and de-duplicated; empty when absent.</summary>
    public static List<string> SoulPresets(SetupTemplate template) => Set(template, SoulPresetsTemplateExtension.KeyName);

    /// <summary>The calendar presets by name; empty when absent.</summary>
    public static Dictionary<string, Dictionary<string, JsonElement>> CalendarPresets(SetupTemplate template) => Presets(template, CalendarPresetsTemplateExtension.KeyName);

    /// <summary>The quota presets by name; empty when absent.</summary>
    public static Dictionary<string, Dictionary<string, JsonElement>> QuotaPresets(SetupTemplate template) => Presets(template, QuotaPresetsTemplateExtension.KeyName);

    private static List<string> Set(SetupTemplate template, string key)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Extensions.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal)]
            : [];
    }

    private static Dictionary<string, Dictionary<string, JsonElement>> Presets(SetupTemplate template, string key)
    {
        ArgumentNullException.ThrowIfNull(template);
        var result = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        if (template.Extensions.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var preset in value.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
            {
                result[preset.Name] = preset.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
            }
        }

        return result;
    }
}
