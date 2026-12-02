using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bazaar.Server.HardwareProbe.Windows;

/// <summary>One WMI or registry row with every scalar property flattened to invariant text.</summary>
public sealed class WindowsRow(IReadOnlyDictionary<string, string> values)
{
    /// <summary>The property as text, or null when absent or null in the source.</summary>
    public string? Text(string name) => values.TryGetValue(name, out var v) ? v : null;

    /// <summary>The property as a whole number, or null.</summary>
    public long? Number(string name) =>
        long.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : null;

    /// <summary>The property as a boolean, or null when it is not true or false.</summary>
    public bool? Bool(string name) => Text(name) switch
    {
        "true" => true,
        "false" => false,
        _ => null,
    };
}

/// <summary>
/// Pure parsers for the Windows sources (doc 74 section 5.2, 14). They take the JSON that <c>ConvertTo-Json</c> produces and return
/// rows. The one-element gotcha is handled here for every collection: <c>ConvertTo-Json</c> unwraps a one-element array into a bare
/// object, and an empty result is nothing at all (Resibo's deep-dive 11 section 5.1).
/// </summary>
public static partial class WindowsParsers
{
    /// <summary>Normalises dictionary-or-list-or-nothing JSON to rows. Anything that is not a JSON object or array of objects is no rows.</summary>
    public static IReadOnlyList<WindowsRow> Rows(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind switch
            {
                JsonValueKind.Object => [Flatten(doc.RootElement)],
                JsonValueKind.Array => [.. doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(Flatten)],
                _ => [],
            };
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The PCI vendor and device ids in a PnP id such as <c>PCI\VEN_10DE&amp;DEV_2684&amp;SUBSYS_...</c>, lower case, or null.</summary>
    public static (string Vendor, string Device)? PciIds(string? pnpId)
    {
        if (pnpId is null)
        {
            return null;
        }

        var m = Pci().Match(pnpId);
        return m.Success ? (m.Groups["v"].Value.ToLowerInvariant(), m.Groups["d"].Value.ToLowerInvariant()) : null;
    }

    /// <summary>The vendor name for an adapter: from the PCI vendor id when known, else from the adapter name.</summary>
    public static string VendorOf(string? pnpId, string name)
    {
        if (PciIds(pnpId) is { } ids && GpuClassifier.VendorName(ids.Vendor) is var v && v != "unknown")
        {
            return v;
        }

        var n = name.ToLowerInvariant();
        return n.Contains("nvidia", StringComparison.Ordinal) ? "nvidia"
            : n.Contains("amd", StringComparison.Ordinal) || n.Contains("radeon", StringComparison.Ordinal) ? "amd"
            : n.Contains("intel", StringComparison.Ordinal) ? "intel"
            : "unknown";
    }

    /// <summary>The disk medium from the <c>BusType</c> and <c>MediaType</c> of <c>Get-PhysicalDisk</c>.</summary>
    public static string DiskMedium(string? busType, string? mediaType) =>
        string.Equals(busType, "NVMe", StringComparison.OrdinalIgnoreCase) ? "nvme"
        : string.Equals(mediaType, "SSD", StringComparison.OrdinalIgnoreCase) ? "ssd"
        : string.Equals(mediaType, "HDD", StringComparison.OrdinalIgnoreCase) ? "hdd"
        : "unknown";

    private static WindowsRow Flatten(JsonElement e)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in e.EnumerateObject())
        {
            var text = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };
            if (text is not null)
            {
                values[p.Name] = text;
            }
        }

        return new WindowsRow(values);
    }

    [GeneratedRegex(@"VEN_(?<v>[0-9A-Fa-f]{4}).*?DEV_(?<d>[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pci();
}
