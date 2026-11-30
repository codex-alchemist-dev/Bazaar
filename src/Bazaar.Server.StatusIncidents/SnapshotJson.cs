using System.Globalization;
using System.Text.Json.Nodes;
using Bazaar.Server.StatusIncidents.Abstractions;

namespace Bazaar.Server.StatusIncidents;

/// <summary>
/// Builds <c>status.json</c> (schema <c>bazaar.status/1</c>, doc 77 section 7.1) from the public DTOs only, as canonical JSON, and
/// holds the closed key allow-list that <see cref="Validate"/> enforces on the way out (doc 77 section 5, layers 1 and 3).
/// </summary>
public static class SnapshotJson
{
    private static readonly string[] _rootKeys =
        ["schema", "generatedAt", "validUntil", "title", "footer", "version", "components", "incidents", "maintenance", "uptime"];
    private static readonly string[] _componentKeys = ["id", "name", "state", "reason"];
    private static readonly string[] _incidentKeys = ["id", "title", "phase", "impact", "startedAt", "resolvedAt", "components", "updates"];
    private static readonly string[] _updateKeys = ["phase", "message", "at", "redacted"];
    private static readonly string[] _maintenanceKeys = ["id", "title", "startsAt", "endsAt", "components"];
    private static readonly string[] _uptimeKeys = ["windowDays", "components"];
    private static readonly string[] _uptimeRowKeys = ["id", "permyriad"];

    public static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string StateName(ComponentState state) => state.ToString().ToLowerInvariant();

    public static string PhaseName(IncidentPhase phase) => phase.ToString().ToLowerInvariant();

    public static string ImpactName(IncidentImpact impact) => impact.ToString().ToLowerInvariant();

    /// <summary>The canonical <c>status.json</c> bytes. These exact bytes are signed.</summary>
    public static byte[] Write(PublicSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var root = new JsonObject
        {
            ["schema"] = PublicSchema.Id,
            ["generatedAt"] = Time(snapshot.GeneratedAt),
            ["validUntil"] = Time(snapshot.ValidUntil),
            ["title"] = snapshot.Title,
        };
        if (!string.IsNullOrEmpty(snapshot.Footer))
        {
            root["footer"] = snapshot.Footer;
        }

        if (!string.IsNullOrEmpty(snapshot.Version))
        {
            root["version"] = snapshot.Version;
        }

        root["components"] = new JsonArray([.. snapshot.Components.Select(ComponentNode)]);
        root["incidents"] = new JsonArray([.. snapshot.Incidents.Select(IncidentNode)]);
        root["maintenance"] = new JsonArray([.. snapshot.Maintenance.Select(MaintenanceNode)]);
        root["uptime"] = new JsonObject
        {
            ["windowDays"] = (long)snapshot.UptimeWindowDays,
            ["components"] = new JsonArray([.. snapshot.Uptime.Where(u => u.Permyriad is not null).Select(UptimeNode)]),
        };
        return CanonicalJson.Write(root);
    }

    /// <summary>One resolved-incident history file (<c>history/yyyy-mm.json</c>).</summary>
    public static byte[] WriteHistory(string month, IReadOnlyList<PublicIncident> incidents)
    {
        var root = new JsonObject
        {
            ["schema"] = PublicSchema.Id,
            ["month"] = month,
            ["incidents"] = new JsonArray([.. incidents.Select(IncidentNode)]),
        };
        return CanonicalJson.Write(root);
    }

    private static JsonNode ComponentNode(PublicComponent c)
    {
        var node = new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["state"] = StateName(c.State) };
        if (!string.IsNullOrEmpty(c.Reason))
        {
            node["reason"] = c.Reason;
        }

        return node;
    }

    private static JsonNode IncidentNode(PublicIncident i)
    {
        var node = new JsonObject
        {
            ["id"] = i.Id.ToString("D", CultureInfo.InvariantCulture),
            ["title"] = i.Title,
            ["phase"] = PhaseName(i.Phase),
            ["impact"] = ImpactName(i.Impact),
            ["startedAt"] = Time(i.StartedAt),
            ["components"] = new JsonArray([.. i.ComponentIds.Select(c => (JsonNode)JsonValue.Create(c)!)]),
            ["updates"] = new JsonArray([.. i.Updates.Select(UpdateNode)]),
        };
        if (i.ResolvedAt is { } resolved)
        {
            node["resolvedAt"] = Time(resolved);
        }

        return node;
    }

    private static JsonNode UpdateNode(PublicIncidentUpdate u) => new JsonObject
    {
        ["phase"] = PhaseName(u.Phase),
        ["message"] = u.Message,
        ["at"] = Time(u.At),
        ["redacted"] = u.Redacted,
    };

    private static JsonNode MaintenanceNode(PublicMaintenance m) => new JsonObject
    {
        ["id"] = m.Id.ToString("D", CultureInfo.InvariantCulture),
        ["title"] = m.Title,
        ["startsAt"] = Time(m.StartsAt),
        ["endsAt"] = Time(m.EndsAt),
        ["components"] = new JsonArray([.. m.ComponentIds.Select(c => (JsonNode)JsonValue.Create(c)!)]),
    };

    private static JsonNode UptimeNode(PublicUptime u) => new JsonObject { ["id"] = u.ComponentId, ["permyriad"] = (long)u.Permyriad!.Value };

    /// <summary>
    /// Checks that <paramref name="json"/> holds only allow-listed keys and the right schema id. Returns the problems (key paths, never
    /// values); empty means valid. Applied to the rendered bytes before any sink sees them.
    /// </summary>
    public static IReadOnlyList<string> Validate(ReadOnlySpan<byte> json)
    {
        var problems = new List<string>();
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return ["not-json"];
        }

        if (node is not JsonObject root)
        {
            return ["root-not-object"];
        }

        if (root["schema"]?.GetValue<string>() != PublicSchema.Id)
        {
            problems.Add("schema");
        }

        CheckKeys(root, _rootKeys, "$", problems);
        CheckArray(root["components"], _componentKeys, "$.components", problems);
        if (root["incidents"] is JsonArray incidents)
        {
            for (var i = 0; i < incidents.Count; i++)
            {
                if (incidents[i] is JsonObject incident)
                {
                    CheckKeys(incident, _incidentKeys, $"$.incidents[{i}]", problems);
                    CheckArray(incident["updates"], _updateKeys, $"$.incidents[{i}].updates", problems);
                }
            }
        }

        CheckArray(root["maintenance"], _maintenanceKeys, "$.maintenance", problems);
        if (root["uptime"] is JsonObject uptime)
        {
            CheckKeys(uptime, _uptimeKeys, "$.uptime", problems);
            CheckArray(uptime["components"], _uptimeRowKeys, "$.uptime.components", problems);
        }

        return problems;
    }

    /// <summary>Reads a <c>bazaar.status/1</c> file back into the public DTOs (the offline path edits the cached snapshot). Null when it does not parse or fails <see cref="Validate"/>.</summary>
    public static PublicSnapshot? Read(ReadOnlySpan<byte> json)
    {
        if (Validate(json).Count > 0 || JsonNode.Parse(json) is not JsonObject root)
        {
            return null;
        }

        static DateTimeOffset T(JsonNode? n) => DateTimeOffset.Parse(n!.GetValue<string>(), CultureInfo.InvariantCulture);
        static IReadOnlyList<string> Ids(JsonNode? n) => [.. (n as JsonArray ?? []).Select(x => x!.GetValue<string>())];
        static ComponentState S(string v) => Enum.Parse<ComponentState>(v, ignoreCase: true);
        static IncidentPhase P(string v) => Enum.Parse<IncidentPhase>(v, ignoreCase: true);

        var uptime = root["uptime"] as JsonObject;
        return new PublicSnapshot(
            T(root["generatedAt"]),
            T(root["validUntil"]),
            root["title"]!.GetValue<string>(),
            root["footer"]?.GetValue<string>(),
            root["version"]?.GetValue<string>(),
            (int)(uptime?["windowDays"]?.GetValue<long>() ?? 90),
            [.. (root["components"] as JsonArray ?? []).OfType<JsonObject>().Select(c => new PublicComponent(
                c["id"]!.GetValue<string>(), c["name"]!.GetValue<string>(), S(c["state"]!.GetValue<string>()), c["reason"]?.GetValue<string>()))],
            [.. (root["incidents"] as JsonArray ?? []).OfType<JsonObject>().Select(i => new PublicIncident(
                Guid.Parse(i["id"]!.GetValue<string>()),
                i["title"]!.GetValue<string>(),
                P(i["phase"]!.GetValue<string>()),
                Enum.Parse<IncidentImpact>(i["impact"]!.GetValue<string>(), ignoreCase: true),
                T(i["startedAt"]),
                i["resolvedAt"] is { } r ? T(r) : null,
                Ids(i["components"]),
                [.. (i["updates"] as JsonArray ?? []).OfType<JsonObject>().Select(u => new PublicIncidentUpdate(
                    P(u["phase"]!.GetValue<string>()), u["message"]!.GetValue<string>(), T(u["at"]), u["redacted"]!.GetValue<bool>()))]))],
            [.. (root["maintenance"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new PublicMaintenance(
                Guid.Parse(m["id"]!.GetValue<string>()), m["title"]!.GetValue<string>(), T(m["startsAt"]), T(m["endsAt"]), Ids(m["components"])))],
            [.. (uptime?["components"] as JsonArray ?? []).OfType<JsonObject>().Select(u => new PublicUptime(
                u["id"]!.GetValue<string>(), (int)u["permyriad"]!.GetValue<long>()))]);
    }

    private static void CheckArray(JsonNode? node, string[] allowed, string path, List<string> problems)
    {
        if (node is not JsonArray array)
        {
            return;
        }

        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject obj)
            {
                CheckKeys(obj, allowed, $"{path}[{i}]", problems);
            }
        }
    }

    private static void CheckKeys(JsonObject obj, string[] allowed, string path, List<string> problems)
    {
        foreach (var (key, _) in obj)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                problems.Add($"{path}.{key}");
            }
        }
    }
}
