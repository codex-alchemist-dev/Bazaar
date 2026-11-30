using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.Setup.Naming;

/// <summary>
/// One-time migration of setup plan files and template.json files from the old layout (Bazaar sections as
/// top-level keys) to the extensions layout (all of them under a top-level <c>extensions</c> object).
/// Both methods are idempotent, leave unknown keys alone and return non-object input unchanged.
/// </summary>
public static class BazaarSetupFileMigration
{
    private const string _extensionsKey = "extensions";
    private const string _databaseKey = "database";

    private static readonly JsonSerializerOptions _writeOptions = new() { WriteIndented = true };

    /// <summary>Moves <c>firstRun</c> and <c>database.gcPartitionCount</c> (or a top-level <c>gcPartitionCount</c>) under <c>extensions</c>.</summary>
    public static string UpgradeSetupFile(string json)
    {
        return Upgrade(json, root =>
        {
            var changed = Move(root, FirstRunPlanExtension.KeyName);
            changed |= Move(root, GcPartitionCountPlanExtension.KeyName);
            if (root[_databaseKey] is JsonObject database)
            {
                changed |= Move(root, GcPartitionCountPlanExtension.KeyName, database);
            }

            return changed;
        });
    }

    /// <summary>Moves <c>gcTypes</c>, <c>kanbanColumns</c>, <c>soulPresets</c>, <c>calendarPresets</c> and <c>quotaPresets</c> under <c>extensions</c>.</summary>
    public static string UpgradeTemplateFile(string json)
    {
        return Upgrade(json, root =>
        {
            var changed = false;
            foreach (var key in new[]
            {
                GcTypesTemplateExtension.KeyName,
                KanbanColumnsTemplateExtension.KeyName,
                SoulPresetsTemplateExtension.KeyName,
                CalendarPresetsTemplateExtension.KeyName,
                QuotaPresetsTemplateExtension.KeyName
            })
            {
                changed |= Move(root, key);
            }

            return changed;
        });
    }

    private static string Upgrade(string json, Func<JsonObject, bool> migrate)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }

        if (node is not JsonObject root || !migrate(root))
        {
            return json;
        }

        return root.ToJsonString(_writeOptions);
    }

    /// <summary>Moves <paramref name="key"/> from <paramref name="source"/> (default: the root) into the root's extensions object. An existing extensions entry wins.</summary>
    private static bool Move(JsonObject root, string key, JsonObject? source = null)
    {
        source ??= root;
        if (!source.TryGetPropertyValue(key, out var value))
        {
            return false;
        }

        if (root[_extensionsKey] is not JsonObject extensions)
        {
            extensions = [];
            root[_extensionsKey] = extensions;
        }

        source.Remove(key);
        if (!extensions.ContainsKey(key))
        {
            extensions[key] = value;
        }

        return true;
    }
}
