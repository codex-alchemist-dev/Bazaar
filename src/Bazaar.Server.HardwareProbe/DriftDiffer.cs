using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.HardwareProbe;

/// <summary>What the differ knows about the install that changes a severity (doc 74 section 8.1).</summary>
public sealed record DriftContext
{
    /// <summary>Devices a ledger pool depends on: removing one is an error, not a warning.</summary>
    public IReadOnlySet<string> PooledDevices { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Driver versions on a refused list (doc 31), as <c>deviceKey|version</c>: entering one is a warning.</summary>
    public IReadOnlySet<string> RefusedDrivers { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>True when a VM backend is configured, which makes lost virtualization an error.</summary>
    public bool VmBackendConfigured { get; init; }

    /// <summary>Facts per provider in the previous run, to see a provider go quiet.</summary>
    public IReadOnlyDictionary<string, int> PreviousProviderFacts { get; init; } = new Dictionary<string, int>();

    /// <summary>Facts per provider in this run.</summary>
    public IReadOnlyDictionary<string, int> CurrentProviderFacts { get; init; } = new Dictionary<string, int>();
}

/// <summary>
/// Diffs two profiles of one device by <c>DeviceKey</c> (doc 74 section 8.1), so a driver update that renames an adapter is not read as
/// a removed adapter. Pure: the same inputs give the same events apart from ids.
/// </summary>
public static class DriftDiffer
{
    /// <summary>Diffs <paramref name="next"/> against <paramref name="previous"/>. No previous profile means no drift.</summary>
    public static IReadOnlyList<DriftEvent> Diff(HardwareProfile? previous, HardwareProfile next, DriftContext context, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(context);
        if (previous is null)
        {
            return [];
        }

        var events = new List<DriftEvent>();
        var before = previous.Facts.GroupBy(f => f.DeviceKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var after = next.Facts.GroupBy(f => f.DeviceKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        foreach (var key in after.Keys.Except(before.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            events.Add(Make(next, DriftKind.DeviceAdded, DriftSeverity.Info, after[key][0], "device appeared", at, null));
        }

        foreach (var key in before.Keys.Except(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var severity = context.PooledDevices.Contains(key) ? DriftSeverity.Error : DriftSeverity.Warn;
            events.Add(Make(next, DriftKind.DeviceRemoved, severity, before[key][0], "device is gone", at, null));
        }

        foreach (var key in before.Keys.Intersect(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            DiffDevice(next, before[key], after[key], context, at, events);
        }

        if (!string.Equals(previous.Source, next.Source, StringComparison.Ordinal))
        {
            events.Add(new DriftEvent(Guid.NewGuid(), next.DeviceId, DriftKind.SourceChanged, DriftSeverity.Info, "profile.source",
                $"profile source changed from {previous.Source} to {next.Source}", at, Fingerprint(next.DeviceClass, DriftKind.SourceChanged, "profile", "source")));
        }

        foreach (var (provider, count) in context.PreviousProviderFacts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (count > 0 && context.CurrentProviderFacts.GetValueOrDefault(provider) == 0)
            {
                events.Add(new DriftEvent(Guid.NewGuid(), next.DeviceId, DriftKind.ProbeDegraded, DriftSeverity.Warn, $"provider:{provider}",
                    $"provider {provider} returned facts last run and none now", at, Fingerprint(next.DeviceClass, DriftKind.ProbeDegraded, "provider", provider)));
            }
        }

        return events;
    }

    private static void DiffDevice(HardwareProfile next, List<MergedFact> before, List<MergedFact> after, DriftContext ctx, DateTimeOffset at, List<DriftEvent> events)
    {
        var b = before.ToDictionary(f => f.Attribute, StringComparer.Ordinal);
        var a = after.ToDictionary(f => f.Attribute, StringComparer.Ordinal);
        foreach (var attribute in b.Keys.Union(a.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            b.TryGetValue(attribute, out var was);
            a.TryGetValue(attribute, out var now);
            var anchor = (now ?? was)!;
            if (was is not null && now is not null && was.Value == now.Value)
            {
                continue;
            }

            if (anchor.Kind == FacetKind.Virtualization)
            {
                var lost = now is not null && attribute is HardwareFacts.Usable or HardwareFacts.HardwareVirtualization && now.Value != "true";
                var severity = lost && ctx.VmBackendConfigured ? DriftSeverity.Error : lost ? DriftSeverity.Warn : DriftSeverity.Info;
                events.Add(Make(next, DriftKind.VirtualizationChanged, severity, anchor, $"{attribute} changed", at, attribute));
            }
            else if (attribute == HardwareFacts.DriverVersion)
            {
                var refused = now is not null && ctx.RefusedDrivers.Contains($"{anchor.DeviceKey}|{now.Value}");
                events.Add(Make(next, DriftKind.DriverChanged, refused ? DriftSeverity.Warn : DriftSeverity.Info, anchor, refused ? "driver entered a refused list" : "driver version changed", at, attribute));
            }
            else
            {
                events.Add(Make(next, DriftKind.AttributeChanged, AttributeSeverity(was, now), anchor, $"{attribute} changed", at, attribute));
            }
        }
    }

    // Shrunk numbers are errors (VRAM 12 GB to 2 GB, a DIMM failed); grown ones are information; a vanished fact is a warning.
    private static DriftSeverity AttributeSeverity(MergedFact? was, MergedFact? now)
    {
        if (was is null)
        {
            return DriftSeverity.Info;
        }

        if (now is null)
        {
            return DriftSeverity.Warn;
        }

        if (long.TryParse(was.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w)
            && long.TryParse(now.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            return n < w ? DriftSeverity.Error : DriftSeverity.Info;
        }

        return DriftSeverity.Info;
    }

    private static DriftEvent Make(HardwareProfile next, DriftKind kind, DriftSeverity severity, MergedFact anchor, string detail, DateTimeOffset at, string? attribute) =>
        new(Guid.NewGuid(), next.DeviceId, kind, severity, anchor.DeviceKey + (attribute is null ? string.Empty : "/" + attribute), detail, at,
            Fingerprint(next.DeviceClass, kind, anchor.Kind.ToString().ToLowerInvariant(), attribute ?? string.Empty));

    /// <summary>
    /// A dedupe fingerprint from device class, drift kind, facet kind and attribute. It never includes a device key, serial or hostname
    /// (doc 74 section 8.2), so the same drift on two installs has the same fingerprint.
    /// </summary>
    public static string Fingerprint(DeviceClass deviceClass, DriftKind kind, string facet, string attribute)
    {
        var text = $"{deviceClass}|{kind}|{facet}|{attribute}".ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
