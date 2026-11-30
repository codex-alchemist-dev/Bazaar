using System.Globalization;

namespace Bazaar.Server.HardwareProbe;

/// <summary>Device class. Not a tier (doc 74 section 5.3).</summary>
public enum DeviceClass
{
    /// <summary>A headless server.</summary>
    Server,

    /// <summary>A desktop or laptop.</summary>
    Desktop,

    /// <summary>A phone.</summary>
    Phone,

    /// <summary>A tablet.</summary>
    Tablet,
}

/// <summary>The axes a profile is tiered on (doc 74 section 5.3). Each consumer reads the axis it needs.</summary>
public enum HardwareAxis
{
    /// <summary>CPU.</summary>
    Compute,

    /// <summary>System memory.</summary>
    Memory,

    /// <summary>GPU for rendering.</summary>
    Graphics,

    /// <summary>GPU and NPU for inference.</summary>
    Accelerator,

    /// <summary>Disks.</summary>
    Storage,

    /// <summary>VM capacity.</summary>
    Virtualization,
}

/// <summary>Tier names (doc 74 section 5.3). Ordered: <see cref="Floor"/> is what an unknown or absent fact yields.</summary>
public enum HardwareTier
{
    /// <summary>Unknown or too small.</summary>
    Floor = 0,

    /// <summary>Light.</summary>
    Light = 1,

    /// <summary>Standard.</summary>
    Standard = 2,

    /// <summary>Heavy.</summary>
    Heavy = 3,

    /// <summary>Max.</summary>
    Max = 4,
}

/// <summary>One merged fact: the winning claim for a device and attribute.</summary>
public sealed record MergedFact(FacetKind Kind, string DeviceKey, string Attribute, string Value, string Source, ClaimConfidence Confidence);

/// <summary>A merged hardware profile for one device (doc 74 section 5.1). Absent facts are unknown, never guessed.</summary>
public sealed record HardwareProfile(
    string DeviceId,
    int Version,
    DateTimeOffset DetectedAt,
    DeviceClass DeviceClass,
    string Source,
    IReadOnlyList<MergedFact> Facts,
    IReadOnlyList<ProbeNote> Notes)
{
    /// <summary>The value of one attribute of one device, or null when no claim exists.</summary>
    public string? Get(string deviceKey, string attribute) =>
        Facts.FirstOrDefault(f => f.DeviceKey == deviceKey && f.Attribute == attribute)?.Value;

    /// <summary>The distinct device keys of one kind, in ordinal order.</summary>
    public IReadOnlyList<string> Devices(FacetKind kind) =>
        [.. Facts.Where(f => f.Kind == kind).Select(f => f.DeviceKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>A numeric attribute, or null when absent or not a whole number.</summary>
    public long? GetLong(string deviceKey, string attribute) =>
        long.TryParse(Get(deviceKey, attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>True when the attribute reads <c>true</c>.</summary>
    public bool IsTrue(string deviceKey, string attribute) =>
        string.Equals(Get(deviceKey, attribute), "true", StringComparison.Ordinal);
}

/// <summary>The tier of one axis. <see cref="Overridden"/> is true when an operator pinned it.</summary>
public sealed record AxisTier(HardwareAxis Axis, HardwareTier Tier, bool Overridden, string Reason);

/// <summary>
/// The tier answer for a profile (doc 74 section 5.3). <see cref="Calibrated"/> is false for a table marked uncalibrated.
/// There is no stored overall tier: <see cref="Overall"/> is the minimum of the axes a consumer lists, never an average.
/// </summary>
public sealed record TierAssessment(
    string DeviceId,
    int ProfileVersion,
    int TableVersion,
    string Calibration,
    bool Calibrated,
    DeviceClass DeviceClass,
    IReadOnlyList<AxisTier> Axes)
{
    /// <summary>The tier of one axis.</summary>
    public HardwareTier Of(HardwareAxis axis) => Axes.FirstOrDefault(a => a.Axis == axis)?.Tier ?? HardwareTier.Floor;

    /// <summary>The minimum tier of the listed axes. An empty list is <see cref="HardwareTier.Floor"/>.</summary>
    public HardwareTier Overall(params HardwareAxis[] axes) =>
        axes.Length == 0 ? HardwareTier.Floor : axes.Min(Of);
}
